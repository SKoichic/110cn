using System.Security.Cryptography;
using System.Text;

namespace S9A1.LauncherUI;

/// <summary>
/// 登录器私有状态的唯一位置：可执行文件旁的 <c>.DNF110CNLauncher</c>。
/// 整个发布目录可以连同配置一起拷走；换机器不需要再去 %LOCALAPPDATA% 找。
/// 只有可执行文件所在目录不可写时才退回旧的用户目录，保证登录器仍能启动。
/// </summary>
internal static class LauncherPaths
{
    internal const string DirectoryName = ".DNF110CNLauncher";

    internal static string Root { get; } = Resolve();

    internal static string SettingsPath => Path.Combine(Root, "settings.json");
    internal static string StandaloneAccountPath => Path.Combine(Root, "standalone-account.json");
    internal static string WebView2Path => Path.Combine(Root, "webview2");
    internal static string UiPath => Path.Combine(Root, "ui");
    internal static string LogsPath => Path.Combine(Root, "logs");
    internal static string CatalogsPath => Path.Combine(Root, "catalogs");

    /// <summary>旧版本把状态写在用户目录；同名文件在新位置缺失时复制一份。</summary>
    internal static void MigrateLegacy()
    {
        if (!string.Equals(Root, LegacyRoot(), StringComparison.OrdinalIgnoreCase))
            CopyMissing(LegacyRoot(), Root);
    }

    private static string LegacyRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "S9A1", "LauncherUI");

    private static string Resolve()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, DirectoryName);
        if (TryCreate(beside)) return beside;
        string legacy = LegacyRoot();
        Directory.CreateDirectory(legacy);
        return legacy;
    }

    private static bool TryCreate(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, ".write-probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void CopyMissing(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        try
        {
            CopyFile(Path.Combine(from, "settings.json"), Path.Combine(to, "settings.json"));
            CopyFile(Path.Combine(from, "standalone-account.json"), Path.Combine(to, "standalone-account.json"));
            CopyTree(Path.Combine(from, "catalogs"), Path.Combine(to, "catalogs"));
            CopyTree(Path.Combine(from, "logs"), Path.Combine(to, "logs"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void CopyFile(string from, string to)
    {
        if (!File.Exists(from) || File.Exists(to)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: false);
    }

    private static void CopyTree(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (string file in Directory.GetFiles(from))
            CopyFile(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string child in Directory.GetDirectories(from))
            CopyTree(child, Path.Combine(to, Path.GetFileName(child)));
    }

    /// <summary>按项目根分隔的日志目录，保持旧布局以免混在同一个文件夹里。</summary>
    internal static string LogsFor(string root) => Path.Combine(LogsPath,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToLowerInvariant())))[..24]);

    /// <summary>按客户端根分隔的目录，保持旧布局。</summary>
    internal static string CatalogsFor(string clientRoot) => Path.Combine(CatalogsPath,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientRoot.ToLowerInvariant())))[..24]);
}
