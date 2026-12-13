using System.Security.Cryptography;
using System.Text;

namespace S9A1.LauncherUI;

/// <summary>
/// 启动器私有状态的唯一位置：可执行文件旁的 <c>LauncherUI</c>。
/// 分散构建时为 <c>&lt;游戏目录&gt;\LauncherUI</c>（程序在 <c>LauncherUI\app</c>，界面在 <c>LauncherUI\ui</c>），
/// 单一文件构建时为 exe 旁的 <c>LauncherUI</c>。整个发布目录可以连同配置一起拷走；
/// 只有可执行文件所在目录不可写时才退回旧的用户目录，保证启动器仍能启动。
/// </summary>
internal static class LauncherPaths
{
    internal const string DirectoryName = "LauncherUI";
    private const string LegacyDirectoryName = ".DNF110CNLauncher";

    internal static string Root { get; } = Resolve();

    internal static string SettingsPath => Path.Combine(Root, "settings.json");
    internal static string StandaloneAccountPath => Path.Combine(Root, "standalone-account.json");
    internal static string WebView2Path => Path.Combine(Root, "webview2");
    internal static string UiPath => Path.Combine(Root, "ui");
    internal static string LogsPath => Path.Combine(Root, "logs");
    internal static string CatalogsPath => Path.Combine(Root, "catalogs");

    /// <summary>旧状态先迁移到新目录；旧用户目录只在缺文件时补齐，避免覆盖同目录下更新的设置。</summary>
    internal static void MigrateLegacy()
    {
        MigrateOldStateDirectory();
        if (!string.Equals(Root, LegacyRoot(), StringComparison.OrdinalIgnoreCase))
            CopyMissing(LegacyRoot(), Root);
    }

    /// <summary>旧状态目录 <c>.DNF110CNLauncher</c> 直接改名为 <c>LauncherUI</c>；新目录已存在时只补文件。</summary>
    private static void MigrateOldStateDirectory()
    {
        foreach (string old in OldStateDirectories())
        {
            if (string.Equals(old, Root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(old)) continue;
            try
            {
                if (!Directory.Exists(Root))
                {
                    Directory.Move(old, Root);
                    return;
                }
                CopyMissing(old, Root);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>旧状态目录可能在 exe 旁边，也可能在游戏目录（分散构建时 exe 在 <c>LauncherUI\app</c>）。</summary>
    private static IEnumerable<string> OldStateDirectories()
    {
        string beside = Path.Combine(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), LegacyDirectoryName);
        yield return beside;
        if (Directory.GetParent(Root) is { } parent)
            yield return Path.Combine(parent.FullName, LegacyDirectoryName);
    }

    private static string LegacyRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "S9A1", "LauncherUI");

    /// <summary>同级还有旧目录 <c>.DNF110CNLauncher</c> 时先改名，让旧设置原样沿用。</summary>
    private static void RenameLegacyBeside(string directory)
    {
        string old = Path.Combine(directory, LegacyDirectoryName);
        string target = Path.Combine(directory, DirectoryName);
        if (!Directory.Exists(old) || Directory.Exists(target)) return;
        try { Directory.Move(old, target); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Resolve()
    {
        // 分散构建：<游戏目录>\LauncherUI\app\DNF110CNLauncherUI.exe → 状态与界面目录是上一级 LauncherUI。
        var baseDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        if (baseDirectory.Name.Equals("app", StringComparison.OrdinalIgnoreCase)
            && baseDirectory.Parent is { } parent
            && parent.Name.Equals(DirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            RenameLegacyBeside(parent.Parent?.FullName ?? parent.FullName);
            if (TryCreate(parent.FullName)) return parent.FullName;
        }

        string beside = Path.Combine(AppContext.BaseDirectory, DirectoryName);
        RenameLegacyBeside(Path.GetDirectoryName(beside)!);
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
