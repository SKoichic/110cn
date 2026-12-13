using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace S9A1.LauncherUI;

/// <summary>
/// 启动器与服务端共用的那一份配置：<c>&lt;服务端&gt;/config/local.json</c>。
/// 启动器只负责把「客户端目录」写进 <c>Resources:ClientDirectory</c>，
/// 服务端据此直接读取该目录下的 <c>Script.pvf</c> 与同目录 <c>sk.dat</c>，不再复制一份到服务端。
/// 其它键（存储、端口、账号白名单等）原样保留，由服务端自己维护。
/// </summary>
internal static class SharedServerConfig
{
    internal static string PathFor(string serverRoot)
        => Path.Combine(Path.GetFullPath(serverRoot), "config", "local.json");

    /// <summary>读取共享配置里的客户端目录；未配置或文件不可读时返回空串。</summary>
    internal static string ReadClientDirectory(string serverRoot)
    {
        try
        {
            string path = PathFor(serverRoot);
            if (!File.Exists(path)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (doc.RootElement.TryGetProperty("Resources", out var resources)
                && resources.TryGetProperty("ClientDirectory", out var value)
                && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return "";
    }

    /// <summary>
    /// 把客户端目录写进共享配置。返回值表示这次是否真的落盘；
    /// 目录无效、服务端没有 <c>config</c> 目录或文件不可写时返回 false，调用方保留自己的兜底值。
    /// </summary>
    internal static bool WriteClientDirectory(string serverRoot, string? clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory)) return false;
        string directory = Path.GetFullPath(clientDirectory);
        string path = PathFor(serverRoot);
        string? configDirectory = Path.GetDirectoryName(path);
        if (configDirectory is null || !Directory.Exists(configDirectory)) return false;

        JsonObject root;
        try
        {
            if (File.Exists(path))
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                root = string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? new JsonObject();
            }
            else root = new JsonObject();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }

        JsonObject resources = root["Resources"] as JsonObject ?? new JsonObject();
        string current = resources["ClientDirectory"] is JsonValue existing && existing.TryGetValue(out string? configured)
            ? configured ?? "" : "";
        if (!string.Equals(current, directory, StringComparison.OrdinalIgnoreCase))
        {
            resources["ClientDirectory"] = directory;
            root["Resources"] = resources;
            try
            {
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }
}
