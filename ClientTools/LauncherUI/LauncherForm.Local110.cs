using System.Text.Json;

namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private string serverPackDir = "";
    private Local110ClientLauncher.LaunchHandle? active110Launch;
    private DateTime launchHoldUntilUtc;
    private bool closingForLaunchHold;
    private Local110ServerController.ServerStatus server110Status = new(false, "", "", 28001, null, "尚未探测服务端");

    private void Refresh110Status()
    {
        server110Status = Local110ServerController.GetStatus(root, serverPackDir);
        bool actualServer = server110Status.Running;
        bool actualGame = Local110ClientLauncher.IsClientRunning(client);
        bool changed = actualServer != serverUp || (!busy && actualGame != gameRunning);
        serverUp = actualServer;
        if (!busy) gameRunning = actualGame;
        if (changed) { SendState(); SendPanelState(); }
    }

    private async Task SetServer110Async(bool start)
    {
        if (busy || serverChanging) return;
        Refresh110Status();
        if (start && serverUp) { Toast("110CN 本地服务端已在运行。"); return; }
        if (!start && !serverUp && server110Status.HostPid is null) { Toast("110CN 本地服务端当前未运行。"); return; }

        string dir = server110Status.ServerDirectory;
        if (!Local110ServerController.IsValidServerPack(dir))
        {
            Toast("未找到 110CN 服务端目录（dist/WinServer110-*），请在系统设置中选择。");
            return;
        }

        busy = serverChanging = true;
        stage = start ? "正在启动 110CN 本地服务端…" : "正在停止 110CN 本地服务端…";
        SendState();
        try
        {
            if (start)
            {
                await Local110ServerController.StartAsync(dir, client, s =>
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { stage = s; SendState(); });
                }, CancellationToken.None);
            }
            else
            {
                await Local110ServerController.StopAsync(dir, s =>
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { stage = s; SendState(); });
                }, CancellationToken.None);
            }
            Refresh110Status();
            Toast(stage);
        }
        catch (Exception ex)
        {
            stage = (start ? "启动服务端失败：" : "停止服务端失败：") + ex.Message;
            Toast(stage);
        }
        finally
        {
            busy = serverChanging = false;
            Refresh110Status();
            SendState();
            SendPanelState();
        }
    }

    private async Task Launch110GameAsync()
    {
        if (busy) return;
        if (string.IsNullOrWhiteSpace(client) || !File.Exists(Path.Combine(client, "DNF.exe")))
        {
            Toast("请先选择包含 DNF.exe 的 110CN 客户端目录。");
            await BrowseClientAsync();
            if (string.IsNullOrWhiteSpace(client) || !File.Exists(Path.Combine(client, "DNF.exe"))) return;
        }

        if (!multiClient && Local110ClientLauncher.IsClientRunning(client))
        {
            Toast("当前客户端已在运行中。");
            return;
        }

        Refresh110Status();
        string dir = server110Status.ServerDirectory;
        if (!Local110ServerController.IsValidServerPack(dir))
        {
            Toast("未找到 110CN 服务端目录（dist/WinServer110-*），请先在系统设置中指定。");
            return;
        }

        busy = true;
        try
        {
            // 1. 如有未应用的 L1 MOD 变更，先自动应用
            var modSnap = ModManager110.Scan(client);
            if (modSnap.NeedsApply && (modSnap.Rows.Count > 0 || modSnap.HasInstalledExtensions))
            {
                stage = "检测到 MOD 变更，正在自动应用…";
                SendState();
                string msg = await Task.Run(() => ModManager110.Apply(client));
                stage = msg;
                SendMods110();
            }

            // 2. 若服务端未就绪，自动一键拉起
            if (!server110Status.Running)
            {
                await Local110ServerController.StartAsync(dir, client, s =>
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { stage = s; SendState(); });
                }, CancellationToken.None);
                Refresh110Status();
            }

            await Local110ServerController.EnsureGatewayAsync(dir, s =>
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { stage = s; SendState(); });
            }, CancellationToken.None);

            // 3. 有本地网关时先注册或登录，用签发的 UIN / 票据 / 频道地址启动；否则走本机直连票据
            Local110ServerController.LaunchAdmission admission;
            if (Local110GatewaySession.TryReadEndpoint(dir, out var endpoint)
                && File.Exists(Path.Combine(dir, "gateway", "HF100.CloudGateway.exe")))
            {
                admission = await Local110GatewaySession.RegisterOrLoginAndLaunchAsync(endpoint, s =>
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { stage = s; SendState(); });
                }, CancellationToken.None);
            }
            else
            {
                admission = Local110ServerController.CreateLaunchAdmission(dir);
            }

            stage = $"正在通过 TCLS 共享内存启动 110CN 客户端（{admission.ChannelHost}:{admission.ChannelPort}）…";
            SendState();

            var previous = active110Launch;
            var launched = Local110ClientLauncher.Launch(client, admission.ChannelHost, admission.ChannelPort, admission.Uin, admission.Token);
            active110Launch = launched;
            previous?.Dispose();
            launchHoldUntilUtc = DateTime.UtcNow.AddSeconds(12);
            _ = Task.Delay(TimeSpan.FromSeconds(12)).ContinueWith(_ => launched.Dispose());
            gameRunning = true;
            stage = $"110CN 客户端已启动（PID {active110Launch.ProcessId} · {admission.ChannelHost}:{admission.ChannelPort}）";
            Toast(stage);
        }
        catch (Exception ex)
        {
            stage = "启动失败：" + ex.Message;
            Toast(stage);
        }
        finally
        {
            busy = false;
            Refresh110Status();
            SendState();
            SendPanelState();
        }
    }

    private void Stop110Game()
    {
        if (string.IsNullOrWhiteSpace(client)) { Toast("尚未选择客户端目录。"); return; }
        int count = Local110ClientLauncher.StopClient(client);
        active110Launch?.Dispose();
        active110Launch = null;
        Refresh110Status();
        Toast(count > 0 ? $"已关闭 {count} 个客户端进程。" : "当前没有正在运行的本项目客户端。");
    }

    private void SendMods110()
    {
        if (view.CoreWebView2 is null) return;
        var snap = ModManager110.Scan(client);
        Send(new
        {
            type = "mods",
            hasClient = snap.HasClient,
            extendPath = snap.ExtendPath,
            pluginsPath = string.IsNullOrWhiteSpace(client) ? "" : Path.Combine(client, "extend"),
            widescreenPath = "",
            widescreenInstalled = false,
            widescreenHasImages = false,
            needsApply = snap.NeedsApply,
            hasInstalledExtensions = snap.HasInstalledExtensions,
            summary = snap.Summary,
            looseWarnings = snap.LooseWarnings,
            rows = snap.Rows
        });
    }

    private void ToggleMod110(JsonElement message)
    {
        string id = Read(message, "id");
        bool enabled = message.TryGetProperty("enabled", out var v) && v.ValueKind == JsonValueKind.True;
        ModManager110.TogglePack(client, id, enabled);
        SendMods110();
    }

    private async Task ApplyMods110Async()
    {
        if (busy) return;
        busy = true;
        stage = "正在应用 L1 资源包 MOD…";
        SendState();
        try
        {
            string msg = await Task.Run(() => ModManager110.Apply(client));
            stage = msg;
            Toast(msg);
        }
        catch (Exception ex)
        {
            stage = "应用 MOD 失败：" + ex.Message;
            Toast(stage);
        }
        finally
        {
            busy = false;
            SendMods110();
            SendState();
        }
    }

    private async Task RestoreMods110Async()
    {
        if (busy) return;
        busy = true;
        stage = "正在还原原版客户端资源…";
        SendState();
        try
        {
            string msg = await Task.Run(() => ModManager110.Restore(client));
            stage = msg;
            Toast(msg);
        }
        catch (Exception ex)
        {
            stage = "还原失败：" + ex.Message;
            Toast(stage);
        }
        finally
        {
            busy = false;
            SendMods110();
            SendState();
        }
    }

    private void OpenExtendFolder110()
    {
        if (string.IsNullOrWhiteSpace(client) || !Directory.Exists(client))
        {
            Toast("请先选择 110CN 客户端目录。");
            return;
        }
        OpenFolder(Path.Combine(client, "extend"));
    }

    private void BrowseServerPack()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择 110CN 服务端目录（包含 game\\Serve100.Host.exe）",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(server110Status.ServerDirectory) ? server110Status.ServerDirectory : root
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!Local110ServerController.IsValidServerPack(dialog.SelectedPath))
        {
            Toast("所选目录缺少 game\\Serve100.Host.exe，请选择有效的 110CN 服务端目录。");
            return;
        }
        serverPackDir = dialog.SelectedPath;
        SaveSettings();
        Refresh110Status();
        SendState();
        Toast("已更新 110CN 服务端目录。");
    }
}
