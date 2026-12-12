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

    public static void Bind(CoreWebView2 core, CoreWebView2Environment environment)
    {
        string uiHost = Path.Combine(Path.GetTempPath(), "S9A1LauncherUI-ui");
        Directory.CreateDirectory(uiHost);
        core.SetVirtualHostNameToFolderMapping("launcher.local", uiHost, CoreWebView2HostResourceAccessKind.DenyCors);
        core.AddWebResourceRequestedFilter("https://launcher.local/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri)) return;
            string path = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            if (path.Length == 0) path = "index.html";
            if (!TryGet(path, out var bytes))
            {
                args.Response = environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain; charset=utf-8");
                return;
            }
            args.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", "Content-Type: " + ContentType(path));
        };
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
