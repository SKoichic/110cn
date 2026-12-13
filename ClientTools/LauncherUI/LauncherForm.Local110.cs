using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private string serverPackDir = "";
    private Local110ClientLauncher.LaunchHandle? active110Launch;
    private DateTime launchHoldUntilUtc;
    private bool closingForLaunchHold;
    private Local110ServerController.ServerStatus server110Status = new(false, "", "", 28001, 28019, null, "尚未探测服务端");
    private string connectHost = "127.0.0.1";
    private bool autoAddress;
    private (string Channel, string Game) localAddresses = ("127.0.0.1", "127.0.0.2");
    private string connectAccount = "local";
    private string? lastDiagnosticPath;
    private string diagnosticError = "";
    private Process? gmWebProcess;

    private void Refresh110Status()
    {
        server110Status = Local110ServerController.GetStatus(AppContext.BaseDirectory, serverPackDir);
        autoAddress = Local110ServerController.IsSqlitePack(server110Status.ServerDirectory);
        if (autoAddress && (!serverUp || !server110Status.Running))
            localAddresses = Serve100.Host.StandaloneAddress.Resolve(Local110ServerController.ReadConfiguredAddress(server110Status.ServerDirectory));
        bool actualServer = server110Status.Running;
        bool actualGame = Local110ClientLauncher.IsClientRunning(client);
        bool changed = actualServer != serverUp || (!busy && actualGame != gameRunning);
        serverUp = actualServer;
        if (!busy) gameRunning = actualGame;
        if (changed) { SendState(); SendPanelState(); }
        PushServerLogs();
    }

    /// <summary>
    /// 登录器与服务端共用 <c>Server/config/local.json</c>：把当前客户端目录写进 <c>Resources:ClientDirectory</c>，
    /// 服务端启动时直接读取该目录的 <c>Script.pvf</c> 与 <c>sk.dat</c>。只对单机 SQLite 包生效。
    /// </summary>
    private void SyncSharedClientDirectory()
    {
        if (string.IsNullOrWhiteSpace(client)) return;
        string serverDir = server110Status.ServerDirectory;
        if (string.IsNullOrWhiteSpace(serverDir) || !Local110ServerController.IsValidServerPack(serverDir)) return;
        if (!Local110ServerController.IsSqlitePack(serverDir)) return;
        SharedServerConfig.WriteClientDirectory(Local110ServerController.HostRoot(serverDir), client);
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
            Toast("未找到单机服务端。默认目录是登录器同目录的 Server 文件夹。");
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
        if (Local110ClientLauncher.IsClientRunning(client))
        {
            Stop110Game();
            return;
        }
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
            Toast("未找到单机服务端。默认目录是登录器同目录的 Server 文件夹。");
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

            // 3. 单机 SQLite 用本机票据；只有带网关的可部署包才走注册登录。端口都从服务端配置读取。
            Local110ServerController.LaunchAdmission admission;
            if (!Local110ServerController.IsSqlitePack(dir)
                && Local110GatewaySession.TryReadEndpoint(dir, out var endpoint)
                && File.Exists(Path.Combine(dir, "gateway", "HF100.CloudGateway.exe")))
            {
                admission = await Local110GatewaySession.RegisterOrLoginAndLaunchAsync(endpoint, s =>
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { stage = s; SendState(); });
                }, CancellationToken.None);
            }
            else if (Local110ServerController.IsSqlitePack(dir))
            {
                stage = $"正在用账号 {connectAccount} 签发单机登录票据…";
                SendState();
                localAddresses = Serve100.Host.StandaloneAddress.Resolve(Local110ServerController.ReadConfiguredAddress(dir));
                var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                // 单机服务按 0.0.0.0 监听再对外通告本机地址，所以这里同时接受通配监听。
                bool Listening(string address, int port)
                {
                    var target = System.Net.IPAddress.Parse(address);
                    return listeners.Any(ep => ep.Port == port
                        && (ep.Address.Equals(System.Net.IPAddress.Any) || ep.Address.Equals(target)));
                }
                if (!Listening(localAddresses.Channel, server110Status.ChannelPort))
                    throw new InvalidOperationException($"本机地址 {localAddresses.Channel} 未监听频道端口 {server110Status.ChannelPort}，请重启单机服务。");
                // 频道目录会把每个频道自己的游戏端口告诉客户端；这些端口必须都在本机地址上监听，
                // 否则切换频道时客户端拿到的地址连不上，只能退回原频道。
                var gamePorts = Local110ServerController.ReadAdditionalPorts(dir).Append(server110Status.GamePort).Distinct();
                foreach (int gamePort in gamePorts)
                    if (!Listening(localAddresses.Game, gamePort))
                        throw new InvalidOperationException($"本机地址 {localAddresses.Game} 未监听游戏端口 {gamePort}，请重启单机服务。");
                admission = Local110ServerController.CreateStandaloneAdmission(dir, localAddresses.Channel, connectAccount);
            }
            else
            {
                admission = Local110ServerController.CreateLaunchAdmission(dir);
                if (!string.IsNullOrWhiteSpace(connectHost))
                    admission = admission with { ChannelHost = connectHost };
            }

            stage = $"正在通过 TCLS 共享内存启动 110CN 客户端（{admission.ChannelHost}:{admission.ChannelPort}）…";
            SendState();

            var previous = active110Launch;
            var launched = Local110ClientLauncher.Launch(client, admission.ChannelHost, admission.ChannelPort, admission.Uin, admission.Token);
            active110Launch = launched;
            previous?.Dispose();
            launchHoldUntilUtc = DateTime.UtcNow.AddSeconds(12);
            // 共享内存要活到客户端退出：客户端切频道/切角色会重新按名字打开 TCLS 映射取服务端地址，
            // 提前释放会让这些重连在客户端侧直接放弃（表现为黑屏后回到原频道）。
            _ = Task.Run(() =>
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById((int)launched.ProcessId);
                    process.WaitForExit();
                }
                catch { }
                finally
                {
                    if (ReferenceEquals(active110Launch, launched)) active110Launch = null;
                    launched.Dispose();
                }
            });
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
            Description = "选择单机服务端目录（包含 Serve110.Host.exe 或 game\\Serve110.Host.exe）",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(server110Status.ServerDirectory) ? server110Status.ServerDirectory : root
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!Local110ServerController.IsValidServerPack(dialog.SelectedPath))
        {
            Toast("所选目录缺少 Serve110.Host.exe，请选择单机服务端目录。");
            return;
        }
        serverPackDir = dialog.SelectedPath;
        SaveSettings();
        Refresh110Status();
        SyncSharedClientDirectory();
        SendState();
        Toast("已更新单机服务端目录。");
    }

    private void SaveConnect(JsonElement message)
    {
        string host = autoAddress ? connectHost : Read(message, "host").Trim();
        string account = Read(message, "account").Trim();
        if (!System.Net.IPAddress.TryParse(host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            Toast("连接地址需要是 IPv4，例如 127.0.0.1。");
            return;
        }
        if (account.Length is < 1 or > 32)
        {
            Toast("账号长度需要在 1 到 32 个字符之间。");
            return;
        }
        connectHost = host;
        connectAccount = account;
        SaveSettings();
        SendState();
        Toast(autoAddress ? "已保存账号，单机地址自动获取。" : "已保存连接地址和账号。");
    }

    private string StandaloneSavePath()
    {
        string hostRoot = server110Status.GameDirectory;
        if (string.IsNullOrWhiteSpace(hostRoot)) return "";
        string relative = "saves/DNFLocalServer.sqlite3";
        foreach (string name in new[] { "local.json", "server.json" })
        {
            string path = Path.Combine(hostRoot, "config", name);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("Storage", out var storage)
                    && storage.TryGetProperty("Sqlite", out var sqlite)
                    && sqlite.TryGetProperty("Path", out var value)
                    && value.GetString() is { Length: > 0 } configured)
                    relative = configured;
            }
            catch { }
        }
        return Path.GetFullPath(Path.Combine(hostRoot, relative));
    }

    private object StandaloneSavesView()
    {
        string save = StandaloneSavePath();
        string folder = string.IsNullOrWhiteSpace(save) ? "" : Path.GetDirectoryName(save)!;
        string backups = string.IsNullOrWhiteSpace(folder) ? "" : Path.Combine(folder, "backups");
        var rows = new List<object>();
        if (Directory.Exists(backups))
        {
            foreach (string file in Directory.GetFiles(backups)
                         .Where(file => SaveExtension(file) is not null)
                         .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                var info = new FileInfo(file);
                rows.Add(new
                {
                    file,
                    name = info.Name,
                    time = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    size = info.Length < 1024 * 1024 ? $"{info.Length / 1024.0:0.0} KB" : $"{info.Length / 1024.0 / 1024.0:0.0} MB"
                });
            }
        }
        bool idle = !busy && !serverChanging && !gameRunning && !serverUp;
        bool hasSave = save.Length > 0 && File.Exists(save);
        return new
        {
            account = connectAccount,
            summary = "单机 SQLite 存档",
            path = hasSave ? save : "尚未生成存档，启动服务端后会自动建库",
            canBackup = idle && hasSave,
            canRestore = idle && rows.Count > 0,
            canOpen = folder.Length > 0,
            rows
        };
    }

    private void BackupStandaloneSave()
    {
        Refresh110Status();
        if (serverUp || gameRunning) { Toast("请先关闭游戏和本地服务，再备份存档。"); return; }
        string save = StandaloneSavePath();
        if (!File.Exists(save)) { Toast("还没有可备份的存档。"); return; }
        string backups = Path.Combine(Path.GetDirectoryName(save)!, "backups");
        Directory.CreateDirectory(backups);
        string target = Path.Combine(backups, "DNFLocalServer-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + SaveExtension(save));
        File.Copy(save, target, overwrite: false);
        CopySaveSidecar(save, target);
        SendState();
        Toast("已备份存档：" + Path.GetFileName(target));
    }

    private void RestoreStandaloneSave(string file)
    {
        Refresh110Status();
        if (serverUp || gameRunning) { Toast("请先关闭游戏和本地服务，再恢复存档。"); return; }
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            ImportStandaloneSave();
            return;
        }
        string backups = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(save)!, "backups"));
        string chosen = Path.GetFullPath(file);
        if (!chosen.StartsWith(backups + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            Toast("只能恢复本机备份目录里的存档。");
            return;
        }
        if (MessageBox.Show(this, "将用所选备份覆盖当前单机存档。", "恢复存档", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        if (File.Exists(save))
        {
            string keep = Path.Combine(backups, "before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + SaveExtension(save));
            File.Copy(save, keep, overwrite: false);
            CopySaveSidecar(save, keep);
        }
        File.Copy(chosen, save, overwrite: true);
        RestoreSaveSidecar(chosen, save);
        SendState();
        Toast("已恢复存档。");
    }

    private void ImportStandaloneSave()
    {
        Refresh110Status();
        if (serverUp || gameRunning) { Toast("请先关闭游戏和本地服务，再更换存档。"); return; }
        using var dialog = new OpenFileDialog { Title = "选择要沿用的单机存档", Filter = "SQLite 存档 (*.sqlite3;*.sqlite)|*.sqlite3;*.sqlite|所有文件|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string save = StandaloneSavePath();
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        if (File.Exists(save)) BackupStandaloneSave();
        File.Copy(dialog.FileName, save, overwrite: true);
        RestoreSaveSidecar(dialog.FileName, save);
        SendState();
        Toast("已载入所选存档。");
    }

    private void OpenStandaloneSaveFolder()
    {
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save)) { Toast("尚未找到单机服务端。"); return; }
        OpenFolder(Path.GetDirectoryName(save)!);
    }

    /// <summary>按扩展名识别存档文件；WAL/SHM 侧车（x.sqlite3-wal）不算存档，备份沿用同名后缀。</summary>
    private static string? SaveExtension(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".sqlite" => ".sqlite",
        ".sqlite3" => ".sqlite3",
        _ => null
    };

    private static void CopySaveSidecar(string source, string target)
    {
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            string from = source + suffix;
            if (File.Exists(from)) File.Copy(from, target + suffix, overwrite: true);
        }
    }

    private static void RestoreSaveSidecar(string source, string target)
    {
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            string dest = target + suffix;
            string from = source + suffix;
            if (File.Exists(from)) File.Copy(from, dest, overwrite: true);
            else if (File.Exists(dest)) File.Delete(dest);
        }
    }

    private long logOffset;
    private string logPath = "";

    private void PushServerLogs()
    {
        if (view.CoreWebView2 is null) return;
        string dir = server110Status.ServerDirectory;
        if (string.IsNullOrWhiteSpace(dir)) return;
        string next = Path.Combine(dir, "runtime", "logs", "host.out.log");
        if (!string.Equals(logPath, next, StringComparison.OrdinalIgnoreCase))
        {
            logPath = next;
            logOffset = 0;
            Send(new { type = "output", reset = true, lines = Array.Empty<object>() });
            Send(new { type = "events", reset = true, items = Array.Empty<object>() });
        }
        if (!File.Exists(logPath)) return;
        try
        {
            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < logOffset) logOffset = 0;
            stream.Seek(logOffset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            var lines = new List<object>();
            var events = new List<object>();
            while (reader.ReadLine() is string line)
            {
                string time = DateTime.Now.ToString("HH:mm:ss");
                string level = line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("Exception", StringComparison.OrdinalIgnoreCase) ? "error"
                    : line.Contains("warn", StringComparison.OrdinalIgnoreCase) ? "warn" : "info";
                lines.Add(new { t = time, s = "本地服务", k = level == "error" ? "error" : "info", x = line });
                events.Add(new { t = time, lv = level, src = "本地服务", kind = "server", msg = line });
            }
            logOffset = stream.Position;
            if (lines.Count == 0) return;
            Send(new { type = "output", lines });
            Send(new { type = "events", items = events });
        }
        catch { }
    }

    private void ExportStandaloneDiagnostics()
    {
        string dir = server110Status.GameDirectory;
        if (string.IsNullOrWhiteSpace(dir)) { Toast("尚未找到单机服务端。"); return; }
        string logs = Path.Combine(dir, "runtime", "logs");
        string output = Path.Combine(dir, "runtime", "diagnostics");
        Directory.CreateDirectory(output);
        string zip = Path.Combine(output, "launcher-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
        if (Directory.Exists(logs))
            System.IO.Compression.ZipFile.CreateFromDirectory(logs, zip);
        else
            Toast("还没有服务端日志。");
        lastDiagnosticPath = File.Exists(zip) ? zip : null;
        diagnosticError = File.Exists(zip) ? "" : "诊断导出失败。";
        SendState();
        Toast(File.Exists(zip) ? "诊断已导出：" + zip : diagnosticError);
    }

    private void OpenDiagnosticFolder()
    {
        string dir = string.IsNullOrWhiteSpace(lastDiagnosticPath)
            ? Path.Combine(server110Status.GameDirectory, "runtime", "diagnostics")
            : Path.GetDirectoryName(lastDiagnosticPath)!;
        if (string.IsNullOrWhiteSpace(dir)) { Toast("还没有诊断文件。"); return; }
        OpenFolder(dir);
    }

    private async Task OpenStandaloneGmAsync()
    {
        Refresh110Status();
        if (!serverUp)
        {
            Toast("请先启动本地服务，再打开 GM 控制台。");
            return;
        }
        string hostRoot = server110Status.GameDirectory;
        string exe = Path.Combine(hostRoot, "Serve110.Host.exe");
        if (!Local110ServerController.IsPortListening(17871))
        {
            var start = new ProcessStartInfo(exe)
            {
                WorkingDirectory = hostRoot,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("--gm-web");
            start.ArgumentList.Add("--root");
            start.ArgumentList.Add(hostRoot);
            start.ArgumentList.Add("--port");
            start.ArgumentList.Add("17871");
            gmWebProcess = Process.Start(start);
            for (int i = 0; i < 40 && !Local110ServerController.IsPortListening(17871); i++)
                await Task.Delay(250);
        }
        if (!Local110ServerController.IsPortListening(17871))
        {
            Toast("GM 控制台没有启动。");
            return;
        }
        Process.Start(new ProcessStartInfo("http://127.0.0.1:17871/") { UseShellExecute = true });
        if (Local110ServerController.IsSqlitePack(server110Status.ServerDirectory))
            Toast("已打开 GM 页面。单机 SQLite 目前不能发放物品，页面会显示存储不可用。");
    }
}
