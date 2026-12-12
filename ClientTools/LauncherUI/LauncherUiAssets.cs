using System.Reflection;
using Microsoft.Web.WebView2.Core;

namespace S9A1.LauncherUI;

internal static class LauncherUiAssets
{
    private static readonly Dictionary<string, byte[]> Files = Load();

    public static bool TryGet(string relativePath, out byte[] bytes)
    {
        string key = relativePath.Replace('\\', '/').TrimStart('/');
        if (Files.TryGetValue(key, out var found))
        {
            bytes = found;
            return true;
        }
        bytes = [];
        return false;
    }

    public static void Bind(CoreWebView2 core)
    {
        core.SetVirtualHostNameToFolderMapping(
            "launcher.local",
            Materialize(),
            CoreWebView2HostResourceAccessKind.DenyCors);
    }

    public static string Materialize()
    {
        if (Files.Count == 0 || !Files.ContainsKey("index.html"))
            throw new InvalidOperationException("登录器界面资源没有打进程序。");

        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "S9A1", "LauncherUI", "ui");
        string stamp = string.Join('\n', Files
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => pair.Key + ":" + pair.Value.Length.ToString()));
        string stampPath = Path.Combine(root, ".stamp");
        if (File.Exists(stampPath)
            && File.ReadAllText(stampPath) == stamp
            && File.Exists(Path.Combine(root, "index.html")))
            return root;

        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        foreach (var pair in Files)
        {
            if (pair.Key.Contains("..", StringComparison.Ordinal)) continue;
            string path = Path.GetFullPath(Path.Combine(root, pair.Key.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, pair.Value);
        }
        File.WriteAllText(stampPath, stamp);
        return root;
    }

    public static string ContentType(string relativePath)
    {
        return Path.GetExtension(relativePath).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".svg" => "image/svg+xml",
            ".webp" => "image/webp",
            ".txt" or ".md" => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };
    }

    private static Dictionary<string, byte[]> Load()
    {
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(LauncherUiAssets).Assembly;
        const string prefix = "launcher-ui/";
        foreach (string name in assembly.GetManifestResourceNames())
        {
            string relative = name.Replace('\\', '/');
            int index = relative.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (index < 0) continue;
            relative = relative[(index + prefix.Length)..];
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null || relative.Length == 0) continue;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            map[relative] = buffer.ToArray();
        }
        return map;
    }
}
