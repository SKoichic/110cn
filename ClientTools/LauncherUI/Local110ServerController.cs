using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace S9A1.LauncherUI;

/// <summary>
/// 110CN 本地服务端一键启停控制器（复用 dist/WinServer110-* 已构建产物）。
/// </summary>
internal static class Local110ServerController
{
    public sealed record ServerStatus(
        bool Running,
        string ServerDirectory,
        string GameDirectory,
        int ChannelPort,
        int? HostPid,
        string Summary);

    public static string ResolveServerDirectory(string root, string? configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory) && IsValidServerPack(configuredDirectory))
            return Path.GetFullPath(configuredDirectory);

        string distDir = Path.Combine(root, "dist");
        if (Directory.Exists(distDir))
        {
            var latest = Directory.GetDirectories(distDir, "WinServer110-*")
                .Where(IsValidServerPack)
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (latest is not null) return Path.GetFullPath(latest);
        }

        return string.IsNullOrWhiteSpace(configuredDirectory) ? "" : Path.GetFullPath(configuredDirectory);
    }

    public static bool IsValidServerPack(string directory)
        => !string.IsNullOrWhiteSpace(directory)
           && File.Exists(Path.Combine(directory, "game", "Serve100.Host.exe"));

    public static int ReadChannelPort(string serverDirectory)
    {
        int port = 28001;
        foreach (string name in new[] { "server.json", "local.json" })
        {
            string path = Path.Combine(serverDirectory, "game", "config", name);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("Server", out var srv)
                    && srv.TryGetProperty("ChannelPort", out var p)
                    && p.TryGetInt32(out int parsed)
                    && parsed is > 0 and <= 65535)
                {
                    port = parsed;
                }
            }
            catch { }
        }
        return port;
    }

    public static bool IsPortListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(ep => ep.Port == port);
        }
        catch { return false; }
    }

    public static ServerStatus GetStatus(string root, string? configuredDirectory)
    {
        string serverDir = ResolveServerDirectory(root, configuredDirectory);
        if (string.IsNullOrWhiteSpace(serverDir) || !IsValidServerPack(serverDir))
            return new ServerStatus(false, serverDir, "", 28001, null, "未找到已构建的 110CN 服务端目录（dist/WinServer110-*）");

        string gameDir = Path.Combine(serverDir, "game");
        int port = ReadChannelPort(serverDir);
        int? pid = FindOwnedProcessPid(Path.Combine(gameDir, "Serve100.Host.exe"));
        bool listening = IsPortListening(port);
        bool running = pid is not null && listening;
        string summary = running
            ? $"110CN 服务端运行中（PID {pid} · 端口 {port}）"
            : pid is not null
                ? $"110CN 服务端启动中（PID {pid}）"
                : "110CN 服务端未运行";
        return new ServerStatus(running, serverDir, gameDir, port, pid, summary);
    }

    public static async Task StartAsync(string serverDirectory, string? clientDirectory, Action<string> onStage, CancellationToken ct)
    {
        if (!IsValidServerPack(serverDirectory))
            throw new InvalidOperationException("未找到有效的 110CN 服务端目录（缺少 game\\Serve100.Host.exe）。");

        string gameDir = Path.Combine(serverDirectory, "game");
        string hostExe = Path.Combine(gameDir, "Serve100.Host.exe");
        int channelPort = ReadChannelPort(serverDirectory);

        // 1. 按需拉起 MySQL（如果目录内自带 mysql 且 3306 未监听）
        if (!IsPortListening(3306))
        {
            string mysqlDir = Path.Combine(serverDirectory, "mysql");
            if (Directory.Exists(mysqlDir))
            {
                string? mysqld = Directory.GetFiles(mysqlDir, "mysqld.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (mysqld is not null)
                {
                    onStage("正在启动本地 MySQL…");
                    string ini = Path.Combine(Directory.GetParent(Path.GetDirectoryName(mysqld)!)!.FullName, "my.ini");
                    var mysqlPsi = new ProcessStartInfo(mysqld)
                    {
                        WorkingDirectory = Path.GetDirectoryName(mysqld)!,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    if (File.Exists(ini)) mysqlPsi.ArgumentList.Add($"--defaults-file={ini}");
                    Process.Start(mysqlPsi);
                    if (!await WaitPortAsync(3306, 90, ct))
                        throw new TimeoutException("MySQL 启动超时（3306 端口未就绪）。");
                }
            }
        }

        // 2. 若服务端缺少 Script.pvf 且客户端存在，自动复制一份只读副本
        string serverPvf = Path.Combine(gameDir, "Data", "Pvf", "Script.pvf");
        if (!File.Exists(serverPvf) && !string.IsNullOrWhiteSpace(clientDirectory))
        {
            string clientPvf = Path.Combine(clientDirectory, "Script.pvf");
            if (File.Exists(clientPvf))
            {
                onStage("正在从客户端准备服务端 Script.pvf…");
                Directory.CreateDirectory(Path.GetDirectoryName(serverPvf)!);
                File.Copy(clientPvf, serverPvf, overwrite: false);
            }
        }

        // 3. 拉起 Serve100.Host.exe（本地直连模式）
        if (FindOwnedProcessPid(hostExe) is null || !IsPortListening(channelPort))
        {
            onStage("正在启动 110CN 服务端，等待 FoundationReady…");
            string logDir = Path.Combine(serverDirectory, "runtime", "logs");
            Directory.CreateDirectory(logDir);
            string outLog = Path.Combine(logDir, "host.out.log");
            string errLog = Path.Combine(logDir, "host.err.log");

            var hostPsi = new ProcessStartInfo(hostExe)
            {
                WorkingDirectory = gameDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            hostPsi.ArgumentList.Add("--root");
            hostPsi.ArgumentList.Add(gameDir);
            ApplyPackEnvironment(hostPsi, serverDirectory);
            hostPsi.Environment["S9A1_SERVER__CLIENT110BRIDGEENABLED"] = "true";

            var hostProcess = Process.Start(hostPsi) ?? throw new InvalidOperationException("无法启动 Serve100.Host.exe。");
            var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _ = PumpStreamAsync(hostProcess.StandardOutput, outLog, line =>
            {
                if (line.Contains("FoundationReady", StringComparison.OrdinalIgnoreCase))
                    readyTcs.TrySetResult(true);
            });
            _ = PumpStreamAsync(hostProcess.StandardError, errLog, null);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(300));
            try
            {
                while (!readyTcs.Task.IsCompleted)
                {
                    if (hostProcess.HasExited)
                        throw new InvalidOperationException($"Serve100.Host 提前退出（退出码 {hostProcess.ExitCode}），请查看 {errLog}。");
                    if (IsPortListening(channelPort))
                        break;
                    await Task.Delay(500, timeoutCts.Token);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"等待服务端 FoundationReady 超时，请查看 {outLog} / {errLog}。");
            }
        }

        await EnsureGatewayAsync(serverDirectory, onStage, ct);
        onStage($"110CN 服务端已就绪（端口 {channelPort}）");
    }

    public static async Task EnsureGatewayAsync(string serverDirectory, Action<string> onStage, CancellationToken ct)
    {
        string gatewayExe = Path.Combine(serverDirectory, "gateway", "HF100.CloudGateway.exe");
        if (!File.Exists(gatewayExe)) return;
        if (!Local110GatewaySession.TryReadEndpoint(serverDirectory, out var endpoint))
            throw new InvalidOperationException("服务端 env.ps1 缺少网关地址，无法注册或登录。");
        if (IsPortListening(endpoint.Port)) return;

        onStage("正在启动本地网关…");
        string logDir = Path.Combine(serverDirectory, "runtime", "logs");
        Directory.CreateDirectory(logDir);
        var start = new ProcessStartInfo(gatewayExe)
        {
            WorkingDirectory = Path.GetDirectoryName(gatewayExe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        ApplyPackEnvironment(start, serverDirectory);
        var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 HF100.CloudGateway.exe。");
        _ = PumpStreamAsync(process.StandardOutput, Path.Combine(logDir, "gateway.out.log"), null);
        _ = PumpStreamAsync(process.StandardError, Path.Combine(logDir, "gateway.err.log"), null);
        if (!await WaitPortAsync(endpoint.Port, 60, ct))
            throw new TimeoutException($"本地网关启动超时（端口 {endpoint.Port} 未就绪），请查看 runtime\\logs\\gateway.err.log。");
    }

    public static async Task StopAsync(string serverDirectory, Action<string> onStage, CancellationToken ct)
    {
        if (!IsValidServerPack(serverDirectory)) return;

        string gameDir = Path.Combine(serverDirectory, "game");
        string hostExe = Path.Combine(gameDir, "Serve100.Host.exe");
        int? hostPid = FindOwnedProcessPid(hostExe);

        if (hostPid is not null)
        {
            onStage("正在通知服务端保存数据并优雅退出…");
            try
            {
                var stopPsi = new ProcessStartInfo(hostExe)
                {
                    WorkingDirectory = gameDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                stopPsi.ArgumentList.Add("--root");
                stopPsi.ArgumentList.Add(gameDir);
                stopPsi.ArgumentList.Add("--request-stop");
                ApplyPackEnvironment(stopPsi, serverDirectory);
                using var req = Process.Start(stopPsi);
                if (req is not null) await req.WaitForExitAsync(ct);
            }
            catch { }

            for (int i = 0; i < 60; i++)
            {
                if (FindOwnedProcessPid(hostExe) is null) break;
                await Task.Delay(500, ct);
            }

            KillOwnedProcesses(hostExe);
        }

        string gatewayExe = Path.Combine(serverDirectory, "gateway", "HF100.CloudGateway.exe");
        if (File.Exists(gatewayExe)) KillOwnedProcesses(gatewayExe);

        onStage("110CN 服务端已停止");
    }

    private static int? FindOwnedProcessPid(string expectedExePath)
    {
        string full = Path.GetFullPath(expectedExePath);
        string name = Path.GetFileNameWithoutExtension(full);
        foreach (var proc in Process.GetProcessesByName(name))
        {
            try
            {
                if (!proc.HasExited
                    && proc.MainModule?.FileName is string actual
                    && Path.GetFullPath(actual).Equals(full, StringComparison.OrdinalIgnoreCase))
                {
                    return proc.Id;
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return null;
    }

    private static void KillOwnedProcesses(string expectedExePath)
    {
        string full = Path.GetFullPath(expectedExePath);
        string name = Path.GetFileNameWithoutExtension(full);
        foreach (var proc in Process.GetProcessesByName(name))
        {
            try
            {
                if (!proc.HasExited
                    && proc.MainModule?.FileName is string actual
                    && Path.GetFullPath(actual).Equals(full, StringComparison.OrdinalIgnoreCase))
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(5000);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private static async Task<bool> WaitPortAsync(int port, int seconds, CancellationToken ct)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            if (IsPortListening(port)) return true;
            await Task.Delay(500, ct);
        }
        return false;
    }

    private static async Task PumpStreamAsync(StreamReader reader, string filePath, Action<string>? onLine)
    {
        try
        {
            await using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            await using var writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
            while (await reader.ReadLineAsync() is string line)
            {
                await writer.WriteLineAsync(line);
                onLine?.Invoke(line);
            }
        }
        catch { }
    }

    public readonly record struct LaunchAdmission(string ChannelHost, int ChannelPort, uint Uin, byte[] Token);

    public static LaunchAdmission CreateLaunchAdmission(string serverDirectory, uint uin = 1)
    {
        var env = ReadPackEnvironment(serverDirectory);
        int port = ReadChannelPort(serverDirectory);
        string host = env.TryGetValue("S9A1_CLOUD_DIRECT_ADDRESS", out string? advertised) && !string.IsNullOrWhiteSpace(advertised)
            ? advertised.Trim()
            : "127.0.0.1";
        bool cloud = env.TryGetValue("S9A1_CLOUD_DIRECT_ENABLED", out string? flag)
            && flag.Equals("true", StringComparison.OrdinalIgnoreCase);
        if (!cloud)
            return new LaunchAdmission("127.0.0.1", port, uin, new byte[16]);
        if (!env.TryGetValue("S9A1_CLOUD_TUNNEL_KEY", out string? keyText))
            throw new InvalidOperationException("服务端 env.ps1 缺少登录密钥，无法签发 110CN 票据。");
        byte[] key = ReadTunnelKey(keyText);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new LaunchAdmission(host, port, uin, CreateNativeTicket(key, uin, now, now.AddHours(6)));
    }

    private static void ApplyPackEnvironment(ProcessStartInfo start, string serverDirectory)
    {
        foreach (var pair in ReadPackEnvironment(serverDirectory))
            start.Environment[pair.Key] = pair.Value;
    }

    private static Dictionary<string, string> ReadPackEnvironment(string serverDirectory)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(serverDirectory, "env.ps1");
        if (!File.Exists(path)) return result;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (!line.StartsWith("$env:", StringComparison.OrdinalIgnoreCase)) continue;
            int eq = line.IndexOf('=');
            if (eq <= 5) continue;
            string name = line[5..eq].Trim();
            string value = line[(eq + 1)..].Trim().Trim('\'', '"');
            if (name.Length > 0) result[name] = value;
        }
        return result;
    }

    private static byte[] ReadTunnelKey(string value)
    {
        if (value.Length != 64 || !value.All(Uri.IsHexDigit))
            throw new InvalidOperationException("服务端登录密钥不是 32 字节十六进制。");
        return Convert.FromHexString(value);
    }

    private static byte[] CreateNativeTicket(byte[] key, uint uin, DateTimeOffset now, DateTimeOffset expires)
    {
        if (uin == 0) throw new ArgumentOutOfRangeException(nameof(uin));
        if (expires <= now || expires - now > TimeSpan.FromHours(12))
            throw new ArgumentOutOfRangeException(nameof(expires));
        uint expiresUnix = (uint)expires.ToUnixTimeSeconds();
        byte[] token = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(token.AsSpan(0, 4), uin);
        BinaryPrimitives.WriteUInt32LittleEndian(token.AsSpan(4, 4), expiresUnix);
        byte[] payload = Encoding.ASCII.GetBytes($"110cn-native-c1-v2|{uin}|{expiresUnix}");
        HMACSHA256.HashData(key, payload).AsSpan(0, 8).CopyTo(token.AsSpan(8, 8));
        return token;
    }
}
