using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace S9A1.LauncherUI;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new LauncherForm(args));
        }
        catch (Exception error)
        {
            // 启动阶段未处理异常没有窗口可弹时留一份日志，便于现场排查（路径在 exe 旁）。
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "startup-error.log"), error.ToString()); } catch { }
            throw;
        }
    }
}

internal sealed partial class LauncherForm : Form
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly Version CurrentVersion = ResolveCurrentVersion();
    private static string CurrentVersionText => CurrentVersion.ToString(3);
    private static readonly Color ShellBackground = Color.FromArgb(11, 13, 22);
    private readonly WebView2 view = new() { Dock = DockStyle.Fill };
    private readonly Panel loader = new LoadingPanel { Dock = DockStyle.Fill, BackColor = ShellBackground };
    private readonly Font loadingFont = new("Microsoft YaHei UI", 28F, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font loadingErrorFont = new("Microsoft YaHei UI", 18F, FontStyle.Regular, GraphicsUnit.Point);
    private readonly System.Windows.Forms.Timer loadingTimer = new() { Interval = 45 };
    private string loadingText = "正在加载启动器……";
    private bool loadingError;
    private double shimmerBand;
    private TaskCompletionSource<bool>? pendingConfirm;
    private string confirmId = "";
    private readonly string settingsPath = LauncherPaths.SettingsPath;
    private Task<CoreWebView2Environment>? environmentTask;
    private Task<string>? uiRootTask;

    private readonly string root;
    private readonly LauncherStartup startup;
    private readonly Mutex instanceMutex;
    private string client = "";

    private bool authenticated = true;
    private bool remember = true;
    private bool multiClient;
    private bool busy;

    private bool gameRunning;
    private string currentPanel = "";
    private string stage = "本地单机模式已就绪";
    private readonly UpdateState update = new();

    private Process? launchProcess;
    private bool syncingOrigin;
    private bool SourceMode => File.Exists(Path.Combine(root, "Tool", "Local-Run.ps1"));
    private CancellationTokenSource? resourceScanCancellation;
    private Task resourceScanTask = Task.CompletedTask;
    private string scanningClient = "";
    private bool closingAfterScan;
    private string? lastOperationLog;
    private GmClientScanState gmScan = new();
    private GmCatalogIndex gmCatalog = new([]);
    private (string Key, Guid Operation)? pendingMail;

    public LauncherForm(string[] args)
    {
        Text = "DNF 110CN · 本地启动器";
        Icon = LauncherIcon.Load();
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        FitWindowToScreen();
        BackColor = ShellBackground;
        DoubleBuffered = true;
        root = ResolveRoot(args);
        startup = LauncherStartup.Parse(args);
        LauncherPaths.MigrateLegacy();
        var mutexName = "Local\\DNF110CNLauncherUI_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant())))[..24];
        instanceMutex = new Mutex(true, mutexName, out var ownsMutex);
        if (!ownsMutex)
        {
            MessageBox.Show(this, "DNF 110CN 启动器已经在运行。", "DNF 110CN 启动器", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Shown += (_, _) => Close();
            return;
        }
        LoadSettings();
        if (!string.IsNullOrWhiteSpace(startup.ClientDirectory)) client = startup.ClientDirectory;
        ApplyKnown110Paths();
        if (string.IsNullOrWhiteSpace(client))
            client = LauncherClientContext.Resolve(root, null, client);
        Controls.Add(view);
        loadingTimer.Tick += (_, _) => AnimateLoadingCover();
        ShowLoadingCover();
        // 界面资源和 WebView2 环境与窗口显示并行准备，避免打开后先白屏一段时间。
        view.DefaultBackgroundColor = ShellBackground;
        uiRootTask = Task.Run(LauncherUiAssets.ResolveUiRoot);
        try { environmentTask = CoreWebView2Environment.CreateAsync(null, LauncherPaths.WebView2Path); }
        catch { environmentTask = null; }
        Refresh110Status();
        SyncSharedClientDirectory();
        serverTimer.Tick += (_, _) => RefreshServerStatus(); serverTimer.Start();
        StartSaveBackupTimer();
        originTimer.Tick += (_, _) => RefreshOriginReport();
        Shown += async (_, _) => await InitializeWebViewAsync();
        FormClosing += async (_, e) =>
        {
            if (syncingOrigin || serverChanging || runProgress.Active || busy) { e.Cancel = true; Toast("正在执行启动或更新任务，请等待完成后关闭。"); return; }
            if (!closingForLaunchHold && DateTime.UtcNow < launchHoldUntilUtc)
            {
                e.Cancel = true;
                Toast("客户端正在读取登录信息，请稍候再关闭。");
                var wait = launchHoldUntilUtc - DateTime.UtcNow;
                _ = Task.Delay(wait).ContinueWith(_ =>
                {
                    if (IsDisposed) return;
                    try
                    {
                        BeginInvoke(() =>
                        {
                            closingForLaunchHold = true;
                            Close();
                        });
                    }
                    catch { }
                });
                return;
            }
            if (!closingAfterScan && !resourceScanTask.IsCompleted)
            {
                e.Cancel = true; resourceScanCancellation?.Cancel();
                await resourceScanTask;
                closingAfterScan = true; if (!IsDisposed) Close();
            }
        };
        FormClosed += (_, _) =>
        {
            serverTimer.Stop(); serverTimer.Dispose(); runProgress.Cleanup();
            saveBackupTimer.Stop(); saveBackupTimer.Dispose();
            loadingTimer.Stop(); loadingTimer.Dispose();

            originCheckCancellation?.Cancel(); originTimer.Stop(); originTimer.Dispose();
            resourceScanCancellation?.Cancel();
            try
            {
                if (launchProcess is { HasExited: false }) launchProcess.Kill(entireProcessTree: true);
            }
            catch { }
            try { instanceMutex.ReleaseMutex(); } catch { }
            instanceMutex.Dispose();
            loadingFont.Dispose();
            loadingErrorFont.Dispose();
        };
    }

    /// <summary>启动遮罩用的面板；双缓冲避免流光动画闪烁。</summary>
    private sealed class LoadingPanel : Panel
    {
        public LoadingPanel() => DoubleBuffered = true;
    }

    private static string ResolveRoot(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
            if (args[i].Equals("--root", StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(args[i + 1]);
        var env = Environment.GetEnvironmentVariable("S9A1_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        var candidate = new DirectoryInfo(AppContext.BaseDirectory);
        while (candidate is not null)
        {
            if (File.Exists(Path.Combine(candidate.FullName, "Tool", "Release", "Start-Game.ps1"))) return candidate.FullName;
            if (File.Exists(Path.Combine(candidate.FullName, "Start-Game.ps1")) && File.Exists(Path.Combine(candidate.FullName, "Serve110.Host.exe"))) return candidate.FullName;
            candidate = candidate.Parent;
        }
        return AppContext.BaseDirectory;
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(settingsPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
            var json = doc.RootElement;
            if (json.TryGetProperty("client", out var c)) client = c.GetString() ?? "";
            if (json.TryGetProperty("serverPackDir", out var sp)) serverPackDir = sp.GetString() ?? "";
            if (json.TryGetProperty("connectHost", out var host) && host.GetString() is { Length: > 0 } hostText) connectHost = hostText;
            if (json.TryGetProperty("connectAccount", out var account) && account.GetString() is { Length: > 0 } accountText) connectAccount = accountText;

            if (json.TryGetProperty("remember", out var r)) remember = r.GetBoolean();
            if (json.TryGetProperty("multiClient", out var m)) multiClient = m.GetBoolean();
        }
        catch { }
    }

    private void SaveSettings()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(new { client, serverPackDir, connectHost, connectAccount, remember, multiClient }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var env = environmentTask is null
                ? await CoreWebView2Environment.CreateAsync(null, LauncherPaths.WebView2Path)
                : await environmentTask;
            string uiRoot = uiRootTask is null ? LauncherUiAssets.ResolveUiRoot() : await uiRootTask;
            await view.EnsureCoreWebView2Async(env);
            var core = view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            LauncherUiAssets.Bind(core, uiRoot);
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "launcher.local") e.Cancel = true;
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) { HideLoadingCover(); return; }
                SetLoadingCoverText("界面加载失败（" + e.WebErrorStatus + "），请关闭后重新打开启动器。");
            };
            core.WebMessageReceived += OnWebMessageReceived;
            core.Navigate("https://launcher.local/index.html");
        }
        catch (Exception ex)
        {
            HideLoadingCover();
            ShowOperationFailure("WebView2 初始化失败：" + ex.Message, null, ex);
            Close();
        }
    }

    /// <summary>用一块不透明的深色遮罩盖住尚未渲染的 WebView2，避免窗口打开后先露出一段空白。</summary>
    private void ShowLoadingCover()
    {
        loadingText = "正在加载启动器……";
        loadingError = false;
        shimmerBand = 0;
        loader.Paint += DrawLoadingCover;
        Controls.Add(loader);
        loader.BringToFront();
        loadingTimer.Start();
    }

    /// <summary>启动文字用流光效果：颜色带随时间横向流动，叠加一条明暗光带，像正在载入。</summary>
    private void AnimateLoadingCover()
    {
        if (loader.IsDisposed) return;
        shimmerBand += 0.032;
        if (shimmerBand >= 1) shimmerBand -= 1;
        loader.Invalidate();
    }

    private void DrawLoadingCover(object? sender, PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        if (loadingError)
        {
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var errorBrush = new SolidBrush(Color.FromArgb(0xf4, 0xa1, 0x9a));
            var area = new RectangleF(loader.ClientSize.Width * 0.1f, loader.ClientSize.Height * 0.4f,
                loader.ClientSize.Width * 0.8f, loader.ClientSize.Height * 0.2f);
            graphics.DrawString(loadingText, loadingErrorFont, errorBrush, area, format);
            return;
        }

        SizeF size = graphics.MeasureString(loadingText, loadingFont);
        float x = (loader.ClientSize.Width - size.Width) / 2;
        float y = (loader.ClientSize.Height - size.Height) / 2;
        var bounds = new RectangleF(x, y, Math.Max(size.Width, 1), Math.Max(size.Height, 1));
        const int stops = 40;
        var colors = new Color[stops];
        var positions = new float[stops];
        for (int i = 0; i < stops; i++)
        {
            double t = (double)i / (stops - 1);
            colors[i] = ShimmerColor(t);
            positions[i] = (float)t;
        }
        using var brush = new LinearGradientBrush(bounds, colors[0], colors[stops - 1], LinearGradientMode.Horizontal)
        {
            InterpolationColors = new ColorBlend(stops) { Colors = colors, Positions = positions }
        };
        graphics.DrawString(loadingText, loadingFont, brush, x, y);
    }

    /// <summary>流光溢彩的取色：一组暖金—香槟白—冰蓝—淡紫—玫瑰的色带随 shimmerBand 横向流动，再叠一层明暗扫光。</summary>
    private Color ShimmerColor(double position)
    {
        double shifted = position - shimmerBand;
        shifted -= Math.Floor(shifted);
        Color baseColor = SamplePalette(shifted);
        double band = (Math.Sin(2 * Math.PI * (position - shimmerBand)) + 1) / 2;
        double factor = 0.72 + 0.28 * band;
        return Color.FromArgb(
            Math.Clamp((int)Math.Round(baseColor.R * factor), 0, 255),
            Math.Clamp((int)Math.Round(baseColor.G * factor), 0, 255),
            Math.Clamp((int)Math.Round(baseColor.B * factor), 0, 255));
    }

    private static readonly Color[] ShimmerPalette =
    [
        Color.FromArgb(0xff, 0xc4, 0x6b),
        Color.FromArgb(0xff, 0xf3, 0xd6),
        Color.FromArgb(0x8f, 0xd6, 0xff),
        Color.FromArgb(0xc2, 0xa5, 0xff),
        Color.FromArgb(0xff, 0x9f, 0xc4),
        Color.FromArgb(0xff, 0xd9, 0x8f),
        Color.FromArgb(0xff, 0xc4, 0x6b)
    ];

    private static Color SamplePalette(double position)
    {
        double scaled = position * (ShimmerPalette.Length - 1);
        int index = Math.Clamp((int)scaled, 0, ShimmerPalette.Length - 2);
        double fraction = scaled - index;
        Color from = ShimmerPalette[index], to = ShimmerPalette[index + 1];
        return Color.FromArgb(
            (int)Math.Round(from.R + (to.R - from.R) * fraction),
            (int)Math.Round(from.G + (to.G - from.G) * fraction),
            (int)Math.Round(from.B + (to.B - from.B) * fraction));
    }

    private void SetLoadingCoverText(string text)
    {
        if (loader.IsDisposed) return;
        loadingTimer.Stop();
        loadingText = text;
        loadingError = true;
        loader.Invalidate();
    }

    private void HideLoadingCover()
    {
        loadingTimer.Stop();
        if (loader.IsDisposed) return;
        Controls.Remove(loader);
        loader.Dispose();
    }

    private void FitWindowToScreen()
    {
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        const double designW = 1600d, designH = 910d;
        double scale = Math.Min(area.Width * 0.94 / designW, area.Height * 0.94 / designH);
        // 4K 显示器上原先的 1.2 上限只有 1920×1092，界面偏小；上限提到 1.8（正好放大 50%）。
        if (scale > 1.8) scale = 1.8;
        int width = (int)Math.Round(designW * scale);
        int height = (int)Math.Round(designH * scale);
        width = Math.Clamp(width, Math.Min(800, area.Width), area.Width);
        height = Math.Clamp(height, Math.Min(455, area.Height), area.Height);
        MinimumSize = new Size(Math.Min(960, width), Math.Min(546, height));
        ClientSize = new Size(width, height);
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var message = doc.RootElement;
            var action = Read(message, "action");
            switch (action)
            {
                case "sync-open": await OpenOriginWindowAsync(); break;
                case "server-start": await SetServer110Async(true); break;
                case "server-stop": await SetServer110Async(false); break;
                case "server-toggle": await SetServer110Async(!serverUp); break;
                case "game-stop": Stop110Game(); break;
                case "browse-server": BrowseServerPack(); break;
                case "save-connect": SaveConnect(message); break;
                case "mods-refresh": SendMods110(); break;
                case "mod-toggle": ToggleMod110(message); break;
                case "mods-apply": await ApplyMods110Async(); break;
                case "mods-restore": await RestoreMods110Async(); break;
                case "mods-open-extend": OpenExtendFolder110(); break;
                case "mods-open-plugins":
                case "mods-open-widescreen":
                case "mods-guide":
                    Toast("当前版本只管理 L1 资源扩展包（extend 目录）。DLL 插件和宽屏补图尚未接入。");
                    break;
                case "extension-set":
                    Toast("自动拾取、随身分解和副本顺图尚未接入 110CN 客户端。");
                    SendState();
                    break;
                case "recheck":
                case "check": await CheckClientAsync(); break;
                case "gm": await OpenStandaloneGmAsync(); break;
                case "export": ExportStandaloneDiagnostics(); break;
                case "open-bundles":
                case "open-last-report": OpenDiagnosticFolder(); break;
                case "open-run": OpenServerLogs(); break;
                case "open-community": Send(new { type = "open", name = "help" }); break;
                case "update-check":
                case "update-download":
                case "update-apply":
                    Send(new { type = "update", state = "unsupported", installed = "110CN 本地版", message = "本地启动器不检查在线更新。" });
                    break;
                case "confirm-reply":
                    if (pendingConfirm is { } pending && Read(message, "id") == confirmId)
                    {
                        bool accepted = message.TryGetProperty("ok", out var okValue) && okValue.ValueKind == JsonValueKind.True;
                        pending.TrySetResult(accepted);
                    }
                    break;
                case "refresh-saves": SendState(); SendPanelState(); break;
                case "backup": BackupStandaloneSave(); break;
                case "delete-backup": await DeleteStandaloneBackupAsync(Read(message, "file")); break;
                case "restore": await RestoreStandaloneSaveAsync(Read(message, "file")); break;
                case "choose-save": ImportStandaloneSave(); break;
                case "open-saves": OpenStandaloneSaveFolder(); break;
                case "start-over-save":
                case "settings-save":
                case "settings-revert":
                case "account-pick":
                    Toast("单机存档请用备份、恢复和选择存档文件。");
                    break;
                case "ready":
                    HideLoadingCover();
                    Refresh110Status();
                    SendState(); SendPanelState(); SendMods110();
                    Send(new { type = "update", state = "unsupported", installed = "110CN 本地版", message = "本地启动器不检查在线更新。" });
                    break;
                case "close": Close(); break;
                case "minimize": WindowState = FormWindowState.Minimized; break;
                case "maximize": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; SendState(); break;
                case "drag": BeginDrag(); break;
                case "resize": ResizeFromEdge(Read(message, "edge")); break;
                case "browse":
                case "choose-client":
                    await BrowseClientAsync();
                    SendMods110();
                    break;
                case "setting": ApplySetting(message); SendState(); SendPanelState(); break;
                case "render-mode": SendState(); break;
                case "panel":
                    currentPanel = Read(message, "page"); SendPanelState();
                    if (currentPanel == "gm" && !busy) await ScanClientResourcesAsync();
                    break;
                case "login": LocalLogin(); break;
                case "logout": authenticated = true; stage = "110CN 本地模式已就绪"; SendState(); break;
                case "launch":
                    await Launch110GameAsync();
                    break;
                case "cancel": originCheckCancellation?.Cancel(); break;
                case "panel-command": await HandlePanelCommandAsync(message); break;
                default: Toast("暂未接入：" + action); break;
            }
        }
        catch (Exception ex) { Reply("error", ex.Message); ShowOperationFailure("启动器操作失败：" + ex.Message, null, ex); }
    }

    private void LocalLogin()
    {
        authenticated = true;
        stage = "本地单机模式已就绪";
        Send(new { type = "account-ready", message = "本地模式" });
        SendState();
    }

    private (string FileName, string WorkingDirectory, string? Dll)? ResolveHostCommand()
    {
        foreach (var exe in new[] { Path.Combine(root, "Serve110.Host.exe"), Path.Combine(root, "Host", "Serve110.Host.exe"), Path.Combine(root, "Server", "Serve110.Host.exe") })
            if (File.Exists(exe)) return (exe, Path.GetDirectoryName(exe)!, null);
        foreach (var dll in new[] { Path.Combine(root, "Serve110.Host.dll"), Path.Combine(root, "Host", "Serve110.Host.dll"), Path.Combine(root, "Server", "Serve110.Host.dll"), Path.Combine(root, "Server", "artifacts", "bin", "Serve100.Host", "release", "Serve110.Host.dll"), Path.Combine(root, "Server", "artifacts", "bin", "Serve100.Host", "debug", "Serve110.Host.dll") })
            if (File.Exists(dll)) return ("dotnet", Path.GetDirectoryName(dll)!, dll);
        return null;
    }

    private static int GetInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.TryGetInt32(out var result) ? result : 0;

    private async Task LaunchGameAsync(bool syncOrigin = false)
    {
        if (busy) return;
        if (syncOrigin && !origin.CanSync) { Toast("请先检查更新并查看提交列表。"); return; }
        if (launchProcess is { HasExited: false }) { Toast("已经有一个启动任务在进行，请等待它完成。"); return; }
        if (!authenticated) { Toast("请先进入本地模式。"); return; }
        if (!await EnsureClientAsync(explain: true)) return;
        var sourceMode = File.Exists(Path.Combine(root, "Tool", "Local-Run.ps1"));
        var script = sourceMode
            ? Path.Combine(root, "Tool", "Local-Run.ps1")
            : File.Exists(Path.Combine(root, "Start-Game.ps1"))
                ? Path.Combine(root, "Start-Game.ps1")
                : Path.Combine(root, "Tool", "Release", "Start-Game.ps1");
        if (!File.Exists(script)) { ShowOperationFailure("找不到 S7 的一键启动脚本：" + script, null); return; }
        runProgress.Clear();
        syncingOrigin = syncOrigin;
        if (syncOrigin) StartOriginMonitor();
        busy = true; stage = syncOrigin ? "正在同步 origin 最新代码，随后编译并启动；请勿关闭启动器" : sourceMode ? "正在准备本地服务端资源，首次启动可能需要几分钟" : "正在启动本地服务端和游戏"; SendState(); SendPanelState();
        lastOperationLog = null;
        try
        {
            lastOperationLog = LauncherDiagnostics.CreateLog(root, "启动游戏");
            string logPath = lastOperationLog;
            var start = startup.CreateCommand(root, client, syncOrigin, syncOrigin ? originReportPath : null, !syncOrigin ? BeginRunProgress() : null);
            var process = Process.Start(LauncherDiagnostics.Capture(start, logPath)) ?? throw new InvalidOperationException("无法启动 S7 启动脚本。");
            launchProcess = process;
            gameRunning = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await process.WaitForExitAsync();
                    var exitCode = process.ExitCode;

                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() =>
                        {
                            if (syncOrigin) FinishOriginMonitor(exitCode);
                            gameRunning = !sourceMode && LauncherServerControl.IsGameRunning(root, client);
                            busy = false;
                            syncingOrigin = false;
                            stage = exitCode == 0 ? (syncOrigin ? "同步、编译及游戏启动完成；新版启动器下次打开生效" : "游戏启动完成") : syncOrigin ? "同步或启动失败，请查看 Work/OriginSync 中的记录" : "游戏启动失败，请查看本地启动日志";
                            bool ready = LauncherServerControl.IsReady(root);
                            if (exitCode == 0 && sourceMode && !ready) stage = "启动脚本已退出，但服务端未就绪，请查看启动日志";
                            runProgress.Finish(exitCode == 0 && ready, stage);
                            if (exitCode != 0 || sourceMode && !ready) ShowOperationFailure(stage + "（退出码 " + exitCode + "）", logPath);
                            SendState(); SendPanelState();
                        });
                    }
                }
                catch (Exception error)
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { if (syncOrigin) FinishOriginMonitor(-1); gameRunning = false; busy = false; syncingOrigin = false; stage = "启动脚本异常：" + error.Message; runProgress.Finish(false, stage); ShowOperationFailure(stage, logPath, error); SendState(); SendPanelState(); });
                }
                finally { process.Dispose(); if (ReferenceEquals(launchProcess, process)) launchProcess = null; }
            });
        }
        catch (Exception ex) { if (syncOrigin) FinishOriginMonitor(-1); busy = false; syncingOrigin = false; stage = "启动失败"; runProgress.Finish(false, ex.Message); ShowOperationFailure("启动失败：" + ex.Message, lastOperationLog, ex); SendState(); SendPanelState(); }
    }

    private void ApplySetting(JsonElement message)
    {
        var key = Read(message, "key");
        var enabled = message.TryGetProperty("enabled", out var value) && value.ValueKind == JsonValueKind.True;
        if (key == "remember") remember = enabled;
        if (key == "multiClient") multiClient = enabled;
        SaveSettings();
    }

    private async Task HandlePanelCommandAsync(JsonElement message)
    {
        var command = Read(message, "command");
        switch (command)
        {
            case "origin-check": await CheckOriginAsync(fetch: true); break;
            case "origin-sync": if (SourceMode) await LaunchGameAsync(syncOrigin: true); break;
            case "update-check": case "update-download": case "update-install": Toast("已停用发布包在线更新，继续使用本地版本。"); break;
            case "open-logs": OpenFolder(lastOperationLog is null ? Path.Combine(LauncherClientContext.ServerRoot(root), "runtime") : Path.GetDirectoryName(lastOperationLog)!); break;
            case "open-saves": OpenFolder(Directory.Exists(LocalSaveManagement.BackupRoot(root)) ? LocalSaveManagement.BackupRoot(root) : Path.Combine(root, "Work")); break;
            case "refresh-saves": SendPanelState(); break;
            case "configure-saves": ConfigureSaves(); break;
            case "select-backup": SelectSave(message); break;
            case "backup": await RunSaveAsync(rehearse: false); break;
            case "restore": await RunSaveAsync(rehearse: true); break;
            case "gm-mail": await RunGmCommandAsync(message, mail: true); break;
            case "gm-wallet": await RunGmCommandAsync(message, mail: false); break;
            case "gm-search": SearchGmCatalog(message); break;
            default: Toast("该功能暂未接入：" + command); break;
        }
    }

    private void SearchGmCatalog(JsonElement message)
    {
        string query = Read(message, "query").Trim();
        string category = Read(message, "category");
        var result = gmCatalog.Search(query, category);
        Send(new { type = "gm-results", query, category, count = result.Total,
            items = result.Items.Select(i => new { id = i.Id, kind = i.Kind, group = i.Group, path = i.Path, name = i.Name }) });
    }

    private async Task RunGmCommandAsync(JsonElement message, bool mail)
    {
        if (busy) return;
        if (!gmScan.Ready) { Toast("请先选择客户端并等待资源解析完成。"); return; }
        if (gmScan.DatabaseStatus != "ready" || gmScan.DatabaseId is not Guid databaseId
            || !Guid.TryParseExact(Read(message, "databaseId"), "D", out Guid displayed) || displayed != databaseId)
        { Toast("角色库状态或身份已变化，请重新读取角色名单。"); return; }
        var host = ResolveHostCommand();
        if (host is null) { Toast("找不到 Serve100.Host，无法发送 GM 邮件。"); return; }
        if (!TryGetUShort(message, "character", out var character) || character == 0 || !gmScan.Characters.Any(c => c.Id == character))
        { Toast("请选择本地角色列表中的目标角色。"); return; }
        var reason = Read(message, "reason").Trim();
        if (reason.Length == 0) reason = "S7 本地 GM 发放";
        uint template = 0, count = 0;
        if (mail && (!TryGetUInt(message, "template", out template) || !gmCatalog.Contains(template)
            || !TryGetUInt(message, "count", out count) || count is 0 or > 1_000_000))
        { Toast("请从搜索结果选择物品，并输入有效数量。"); return; }
        string mailKey = $"{databaseId:N}|{character}|{template}|{count}|{reason}";
        if (mail && pendingMail is { } pending && pending.Key != mailKey)
        { Toast("上一封邮件结果尚未确认，请使用原角色、物品、数量和原因重试，避免重复发放。"); return; }
        var operation = mail ? pendingMail?.Operation ?? Guid.NewGuid() : CharacterBoundWalletOperation(character);
        var start = new ProcessStartInfo(host.Value.FileName)
        {
            WorkingDirectory = host.Value.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (host.Value.Dll is not null) start.ArgumentList.Add(host.Value.Dll);
        start.ArgumentList.Add(mail ? "--gm-mail" : "--gm-wallet"); start.ArgumentList.Add(operation.ToString());
        start.ArgumentList.Add("--root"); start.ArgumentList.Add(LauncherClientContext.ServerRoot(root));
        start.ArgumentList.Add("--database-id"); start.ArgumentList.Add(databaseId.ToString("D"));
        start.ArgumentList.Add(mail ? "--template" : "--cera");
        if (mail)
        {
            start.ArgumentList.Add(template.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--count"); start.ArgumentList.Add(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            if (!TryGetLong(message, "cera", out var cera) || !TryGetLong(message, "gold", out var gold) || cera < 0 || gold < 0 || cera == 0 && gold == 0)
            { Toast("请输入点券或金币数量。"); return; }
            start.ArgumentList.Add(cera.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--gold"); start.ArgumentList.Add(gold.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        start.ArgumentList.Add("--account"); start.ArgumentList.Add("local");
        start.ArgumentList.Add("--character"); start.ArgumentList.Add(character.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--reason"); start.ArgumentList.Add(reason);
        busy = true; stage = mail ? "正在准备 GM 邮件…" : "正在更新角色钱包…"; SendState(); SendPanelState();
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 GM 操作进程。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            if (mail) pendingMail = (mailKey, operation);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); } catch { } throw; }
            var text = await stdout; var error = await stderr;
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException(error.Trim());
            var reply = GmCommandWire.ParseReply(text);
            if (GmCommandWire.Confirmed(reply, operation, template, count) && process.ExitCode == 0)
            {
                if (mail) pendingMail = null;
                stage = mail ? $"邮件已发送：角色 {character}，物品 {template} × {count}，邮件号 {reply.MailGrant!.MailId}" : "角色钱包已更新";
                Toast(stage);
            }
            else if (mail && reply.OperationId == operation && reply.Status == "Queued" && reply.ReadBack)
            {
                pendingMail = null;
                stage = $"离线投递已保存：角色 {character}，物品 {template} × {count}；进入城镇后自动送达。";
                Toast(stage);
            }
            else if (reply.OperationId == operation && reply.Status is "Rejected" or "Forbidden" or "NotSent" or "NotConnected")
            {
                if (mail) pendingMail = null;
                stage = reply.Status == "Forbidden" ? "服务端未授权本地账号使用 GM，请配置 Gameplay.GmAccounts 后重启服务端。"
                    : reply.Reason?.Contains("online owner", StringComparison.Ordinal) == true ? "目标角色未在线，请用选定角色进入城镇后再发送。"
                    : reply.Reason?.Contains("ready town owner", StringComparison.Ordinal) == true ? "目标角色需要返回城镇后再发送。"
                    : string.IsNullOrWhiteSpace(reply.Reason) ? "GM 操作被拒绝" : reply.Reason;
                Toast(stage);
            }
            else throw new InvalidDataException(reply.Reason ?? "服务端未确认发放结果");
        }
        catch (OperationCanceledException) { stage = "GM 操作超时，结果未确认；邮件原参数重试会复用操作编号"; Toast(stage); }
        catch (Exception error) { stage = "GM 操作未完成确认：" + error.Message; ShowOperationFailure(stage, null, error); }
        finally { busy = false; SendState(); SendPanelState(); }
    }

    private static bool TryGetUInt(JsonElement element, string name, out uint value)
    {
        bool valid = GmCommandWire.TryInteger(element, name, out long number) && number is >= 0 and <= uint.MaxValue;
        value = valid ? (uint)number : 0; return valid;
    }
    private static bool TryGetUShort(JsonElement element, string name, out ushort value)
    {
        bool valid = GmCommandWire.TryInteger(element, name, out long number) && number is >= 0 and <= ushort.MaxValue;
        value = valid ? (ushort)number : (ushort)0; return valid;
    }
    private static bool TryGetLong(JsonElement element, string name, out long value)
        => GmCommandWire.TryInteger(element, name, out value);
    private static Guid CharacterBoundWalletOperation(ushort character)
    {
        var bytes = Guid.NewGuid().ToByteArray();
        bytes[0] = (byte)character; bytes[1] = (byte)(character >> 8);
        bytes[2] = 0x57; bytes[3] = 0x31;
        return new Guid(bytes);
    }

    private void ApplyKnown110Paths()
    {
        const string known = @"D:\MySpace\DNF\WinServer110";
        if (string.IsNullOrWhiteSpace(client))
        {
            string knownClient = Path.Combine(known, "client");
            if (File.Exists(Path.Combine(knownClient, "DNF.exe"))) client = knownClient;
        }
        if (string.IsNullOrWhiteSpace(serverPackDir))
        {
            string beside = Local110ServerController.DefaultServerDirectory(root);
            if (Local110ServerController.IsValidServerPack(beside)) serverPackDir = beside;
        }
    }

    private void OpenServerLogs()
    {
        string dir = server110Status.ServerDirectory;
        string logs = string.IsNullOrWhiteSpace(dir) ? Path.Combine(root, "dist") : Path.Combine(dir, "runtime", "logs");
        OpenFolder(logs);
    }

    private void SendState()
    {
        if (view.CoreWebView2 is null) return;
        bool clientOk = !string.IsNullOrWhiteSpace(client) && File.Exists(Path.Combine(client, "DNF.exe"));
        string serverState = serverChanging ? "starting" : serverUp ? "running" : "stopped";
        Send(new
        {
            type = "state",
            protectedDiagnostics = true,
            clientDirectory = client ?? "",
            busy,
            busyText = busy ? stage : "",
            report = new { busy = false, path = lastDiagnosticPath ?? "", error = diagnosticError, entries = 0, skipped = 0 },
            client = new
            {
                text = clientOk ? "已就绪" : "未选择",
                tone = clientOk ? "ready" : "warn",
                detail = client ?? ""
            },
            clients = gameRunning ? new object[] { new { path = client } } : Array.Empty<object>(),
            stage = new { text = stage, tone = "" },
            launch = new { text = busy ? "请稍候" : gameRunning ? "关闭游戏" : "开始游戏", enabled = !busy },
            saves = StandaloneSavesView(),
            standalone = new
            {
                server = server110Status.ServerDirectory,
                autoAddress,
                host = autoAddress ? localAddresses.Channel : connectHost,
                gameHost = autoAddress ? localAddresses.Game : connectHost,
                account = connectAccount,
                channelPort = server110Status.ChannelPort,
                gamePort = server110Status.GamePort,
                clientScriptPvf = string.IsNullOrWhiteSpace(client) ? "" : Path.Combine(client, "Script.pvf")
            },
            progress = busy ? new { text = stage, detail = stage, tone = "", working = stage } : null,
            serverButtons = new
            {
                start = !serverUp && !busy,
                stop = serverUp && !busy,
                toggleText = serverUp ? "停止本地服务" : "启动本地服务"
            },
            ports = new object[]
            {
                new { role = "频道", endpoint = (autoAddress ? localAddresses.Channel : connectHost) + ":" + server110Status.ChannelPort, listener = Local110ServerController.IsPortListening(server110Status.ChannelPort) ? "监听中" : "未监听", established = 0, foreign = false, idle = !serverUp },
                new { role = "游戏", endpoint = (autoAddress ? localAddresses.Game : connectHost) + ":" + server110Status.GamePort, listener = Local110ServerController.IsPortListening(server110Status.GamePort) ? "监听中" : "未监听", established = 0, foreign = false, idle = !serverUp }
            },
            channels = Array.Empty<object>(),
            preflight = BuildPreflight(clientOk),
            version = "110CN " + CurrentVersionText,
            config = server110Status.ServerDirectory,
            server = new
            {
                state = serverState,
                api = serverUp,
                outdated = false,
                @short = serverChanging ? "切换中" : serverUp ? "运行中" : "未启动",
                footer = serverUp ? "本地服务运行中" : "本地服务未启动",
                summary = server110Status.Summary,
                versionDetail = "",
                runDirectory = string.IsNullOrWhiteSpace(server110Status.ServerDirectory)
                    ? "" : Path.Combine(server110Status.ServerDirectory, "runtime", "logs")
            },
            extensions = new { autoPickup = false, portableDisjoint = false, dungeonAdvance = false }
        });
    }

    private object[] BuildPreflight(bool clientOk)
    {
        bool pack = Local110ServerController.IsValidServerPack(server110Status.ServerDirectory);
        string clientPvf = string.IsNullOrWhiteSpace(client) ? "" : Path.Combine(client, "Script.pvf");
        string clientSkDat = string.IsNullOrWhiteSpace(client) ? "" : Path.Combine(client, "sk.dat");
        bool hasClientPvf = clientPvf.Length > 0 && File.Exists(clientPvf) && File.Exists(clientSkDat);
        string bundledPvf = string.IsNullOrWhiteSpace(server110Status.GameDirectory)
            ? "" : Path.Combine(server110Status.GameDirectory, "Data", "Pvf", "Script.pvf");
        bool hasBundledPvf = bundledPvf.Length > 0 && File.Exists(bundledPvf);
        return
        [
            new { name = "110CN 客户端", state = clientOk ? "ok" : "error", detail = clientOk ? client : "尚未选择包含 DNF.exe 的目录" },
            new { name = "单机服务端", state = pack ? "ok" : "error", detail = pack ? server110Status.ServerDirectory : "未找到启动器同目录的 Server 文件夹" },
            new { name = "频道端口", state = serverUp ? "ok" : "warn", detail = $"配置 {server110Status.ChannelPort}" + (serverUp ? "，正在监听" : "，服务端未启动") },
            new { name = "游戏端口", state = serverUp ? "ok" : "warn", detail = $"配置 {server110Status.GamePort}" + (Local110ServerController.IsPortListening(server110Status.GamePort) ? "，正在监听" : "，服务端未启动") },
            new { name = "Script.pvf", state = hasClientPvf || hasBundledPvf ? "ok" : "error",
                detail = hasClientPvf ? "服务端直接读取客户端目录的 Script.pvf 与 sk.dat"
                    : hasBundledPvf ? "使用服务端自带的 Script.pvf 副本" : "客户端目录缺少 Script.pvf 或 sk.dat" }
        ];
    }

    private void SendPanelState()
    {
        originWindow?.Send(JsonSerializer.Serialize(new { type = "sync-state", root, client, version = CurrentVersionText,
            sourceMode = SourceMode, serverUp, busy, origin, originReportPath, originElapsedSeconds,
            originChecking, originBusy = originChecking || syncingOrigin }, JsonOptions));
        if (view.CoreWebView2 is null || string.IsNullOrEmpty(currentPanel)) return;
        Send(new { type = "panel-state", page = currentPanel, preview = false, busy, client, sourceMode = SourceMode, origin, originElapsedSeconds, originChecking, originBusy = originChecking || syncingOrigin, version = "S7 LauncherUI " + CurrentVersionText, settings = new { multiClient, remember, canRemember = true }, update, gm = gmScan, assist = new { accounts = Array.Empty<object>(), canLaunchAlt = false }, wallpaper = new { mode = "image", customPath = "", fileName = "", builtinAvailable = false, problem = "" }, saves = currentPanel == "saves" ? SavesView() : null, patches = Array.Empty<object>(), logs = new { text = "", details = false, server = "本地服务端", up = serverUp, canToggle = false }, cache = new { status = "未建立", percent = (int?)null, stage = "", canBuild = false, canCancel = false } });
    }


    private static Version ResolveCurrentVersion()
    {
        var version = typeof(LauncherForm).Assembly.GetName().Version;
        return version is { Major: >= 0, Minor: >= 0, Build: >= 0 }
            ? new Version(version.Major, version.Minor, version.Build)
            : new Version(0, 1, 2);
    }

    private void Toast(string message) => Reply("toast", message);

    /// <summary>
    /// 用启动器自己的确认弹窗（WebView2 里的小模态）替代系统 MessageBox。
    /// 页面点击后回 <c>confirm-reply</c>，带同一个 id 才认；超时或页面不可用时按取消处理。
    /// </summary>
    private async Task<bool> ConfirmAsync(string title, string text, string ok = "确定", string cancel = "取消")
    {
        if (view.CoreWebView2 is null) return false;
        string id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingConfirm = completion;
        confirmId = id;
        Send(new { type = "confirm", id, title, text, ok, cancel });
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        using var registration = timeout.Token.Register(() => completion.TrySetResult(false));
        try { return await completion.Task; }
        finally
        {
            if (ReferenceEquals(pendingConfirm, completion)) { pendingConfirm = null; confirmId = ""; }
        }
    }

    private void Reply(string type, string message)
    {
        Send(new { type, message });
        originWindow?.Send(JsonSerializer.Serialize(new { type, message }, JsonOptions));
    }
    private void Send(object value) => view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(value, JsonOptions));
    private static string Read(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private void OpenFolder(string path) { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true }); }
    private void BeginDrag() { NativeMethods.ReleaseCapture(); NativeMethods.SendMessage(Handle, 0xA1, (nint)2, 0); }
    private void ResizeFromEdge(string edge) { var hit = edge switch { "left" => 10, "right" => 11, "top" => 12, "top-left" => 13, "top-right" => 14, "bottom" => 15, "bottom-left" => 16, "bottom-right" => 17, _ => 0 }; if (hit != 0) { NativeMethods.ReleaseCapture(); NativeMethods.SendMessage(Handle, 0xA1, (nint)hit, 0); } }

    private sealed class UpdateState
    {
        public bool Supported { get; set; }
        public bool Available { get; set; }
        public bool LauncherAvailable { get; set; }
        public bool ServerAvailable { get; set; }
        public string Version { get; set; } = "";
        public string ServerVersion { get; set; } = "";
        public string PackageUrl { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string Status { get; set; } = "已停用发布包在线更新";
        public string Notes { get; set; } = "使用本地已编译版本，不检测、下载或安装远端发布包。";
        public int? Percent { get; set; }
        public bool CanCheck { get; set; }
        public bool CanDownload { get; set; }
        public bool CanInstall { get; set; }
        public bool CanCancel { get; set; }
        public string DownloadedPath { get; set; } = "";
    }

    private sealed class GmClientScanState
    {
        public bool Ready { get; set; }
        public bool Loading { get; set; }
        public string Status { get; set; } = "尚未选择客户端";
        public string CatalogPath { get; set; } = "";
        public string PvfSha256 { get; set; } = "";
        public int EquipmentCount { get; set; }
        public int StackableCount { get; set; }
        public int ImagePackCount { get; set; }
        public string DatabaseStatus { get; set; } = "";
        public Guid? DatabaseId { get; set; }
        public List<GmCharacterState> Characters { get; set; } = [];
    }
    private sealed record GmCharacterState(int Id, string Name);

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);
    }
}
