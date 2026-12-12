using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace S9A1.LauncherUI;

/// <summary>
/// 对本机网关做一次注册或登录，再取 110CN 直连票据。已保存的账号直接登录。
/// </summary>
internal static class Local110GatewaySession
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string AccountName = "localplay";

    internal readonly record struct GatewayEndpoint(Uri BaseUri, string Fingerprint, int Port);

    public static bool TryReadEndpoint(string serverDirectory, out GatewayEndpoint endpoint)
    {
        endpoint = default;
        var env = ReadEnvironment(serverDirectory);
        if (!env.TryGetValue("HF100_GATEWAY_URLS", out string? raw) || string.IsNullOrWhiteSpace(raw))
            return false;
        string[] parts = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        string first = parts[0];
        if (!Uri.TryCreate(first, UriKind.Absolute, out var parsed) || parsed.Scheme != "https")
            return false;
        string host = parsed.Host is "0.0.0.0" or "*" or "+" or "::" ? "127.0.0.1" : parsed.Host;
        var uri = new UriBuilder(parsed) { Host = host, Path = "/" }.Uri;
        string fingerprint = ReadFingerprint(serverDirectory);
        endpoint = new GatewayEndpoint(uri, fingerprint, uri.Port);
        return true;
    }

    public static async Task<Local110ServerController.LaunchAdmission> RegisterOrLoginAndLaunchAsync(
        GatewayEndpoint endpoint, Action<string> onStage, CancellationToken ct)
    {
        if (endpoint.Fingerprint.Length != 64)
            throw new InvalidOperationException("缺少 tls\\fingerprint.txt，无法确认本地网关证书。");

        string accountPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "S9A1", "LauncherUI", "standalone-account.json");
        bool existed = File.Exists(accountPath);
        AccountCredential credential = existed ? LoadCredential(accountPath) : CreateCredential();

        using var http = CreateClient(endpoint);
        if (existed)
        {
            onStage($"正在登录已有账号 {credential.Account}…");
        }
        else
        {
            onStage($"正在注册本机账号 {credential.Account}…");
            var registered = await PostAsync(http, "api/v1/register", credential, ct);
            if (registered.Status == 409)
                throw new InvalidOperationException($"账号 {credential.Account} 已在服务器注册，但本机没有原密码。");
            if (registered.Status is < 200 or >= 300)
                throw new InvalidOperationException(registered.Message ?? $"注册失败（HTTP {registered.Status}）。");
            SaveCredential(accountPath, credential);
            onStage($"正在登录 {credential.Account}…");
        }

        var login = await PostAsync(http, "api/v1/login", credential, ct);
        if (login.Status == 401)
            throw new InvalidOperationException(existed
                ? $"已保存的账号 {credential.Account} 密码与服务器不一致。"
                : "注册后登录失败。");
        if (login.Status is < 200 or >= 300)
            throw new InvalidOperationException(login.Message ?? $"登录失败（HTTP {login.Status}）。");
        string token = ReadToken(login.Body);
        try
        {
            onStage("正在获取游戏启动票据…");
            using var launch = await http.PostAsync("api/v1/launch", JsonContent(new { token }), ct);
            string launchBody = await launch.Content.ReadAsStringAsync(ct);
            if (!launch.IsSuccessStatusCode)
                throw new InvalidOperationException(ReadMessage(launchBody) ?? $"获取启动票据失败（HTTP {(int)launch.StatusCode}）。");
            return ReadAdmission(launchBody);
        }
        finally
        {
            try
            {
                using var logout = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session");
                logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var logoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                logoutCts.CancelAfter(TimeSpan.FromSeconds(3));
                await http.SendAsync(logout, logoutCts.Token);
            }
            catch { }
        }
    }

    private static HttpClient CreateClient(GatewayEndpoint endpoint)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => CertificateMatches(cert, endpoint.Fingerprint)
        };
        return new HttpClient(handler)
        {
            BaseAddress = endpoint.BaseUri,
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    private static bool CertificateMatches(X509Certificate2? certificate, string expectedPin)
    {
        if (certificate is null || expectedPin.Length != 64) return false;
        byte[] actual = certificate.GetCertHash(HashAlgorithmName.SHA256);
        return CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(expectedPin));
    }

    private static async Task<GatewayReply> PostAsync(HttpClient http, string path, AccountCredential credential, CancellationToken ct)
    {
        using var response = await http.PostAsync(path, JsonContent(new { account = credential.Account, password = credential.Password }), ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        return new GatewayReply((int)response.StatusCode, ReadCode(body), ReadMessage(body), body);
    }

    private static StringContent JsonContent(object value)
        => new(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json");

    private static string ReadToken(string body)
    {
        using var doc = JsonDocument.Parse(body);
        string? token = Find(doc.RootElement, "token")?.GetString();
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("登录返回缺少会话票据。");
        return token;
    }

    private static Local110ServerController.LaunchAdmission ReadAdmission(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        uint uin = Find(root, "uin")?.GetUInt32() ?? 0;
        string tokenHex = Find(root, "nativeTokenHex")?.GetString() ?? "";
        string host = Find(root, "channelHost")?.GetString() ?? "";
        int port = Find(root, "channelPort")?.GetInt32() ?? 0;
        if (uin == 0 || tokenHex.Length != 32 || string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
            throw new InvalidOperationException("网关签发的启动票据无效。");
        return new Local110ServerController.LaunchAdmission(host, port, uin, Convert.FromHexString(tokenHex));
    }

    private static string? ReadCode(string body) => ReadString(body, "code");
    private static string? ReadMessage(string body) => ReadString(body, "message");

    private static string? ReadString(string body, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var value = Find(doc.RootElement, name);
            return value?.ValueKind == JsonValueKind.String ? value.Value.GetString() : null;
        }
        catch { return null; }
    }

    private static JsonElement? Find(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        return null;
    }

    private static AccountCredential LoadCredential(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        string account = root.TryGetProperty("account", out var a) ? a.GetString() ?? "" : "";
        string password = root.TryGetProperty("password", out var p) ? p.GetString() ?? "" : "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(account, "^[a-z0-9_]{3,32}$") || password.Length is < 8 or > 128)
            throw new InvalidOperationException("本机保存的账号文件无效。");
        return new AccountCredential(account, password);
    }

    private static AccountCredential CreateCredential()
    {
        const string alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(20);
        var password = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++) password[i] = alphabet[bytes[i] % alphabet.Length];
        return new AccountCredential(AccountName, new string(password));
    }

    private static void SaveCredential(string path, AccountCredential credential)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { account = credential.Account, password = credential.Password }, Json));
    }

    private static string ReadFingerprint(string serverDirectory)
    {
        string path = Path.Combine(serverDirectory, "tls", "fingerprint.txt");
        if (!File.Exists(path)) return "";
        string text = File.ReadAllText(path).Trim().Replace(" ", "").Replace(":", "");
        return text.Length == 64 && text.All(Uri.IsHexDigit) ? text.ToUpperInvariant() : "";
    }

    private static Dictionary<string, string> ReadEnvironment(string serverDirectory)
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

    private sealed record AccountCredential(string Account, string Password);
    private sealed record GatewayReply(int Status, string? Code, string? Message, string Body);
}
