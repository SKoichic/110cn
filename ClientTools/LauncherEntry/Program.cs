using System.Diagnostics;
using System.Runtime.InteropServices;

namespace S9A1.LauncherEntry;

/// <summary>
/// 分散构建的入口：游戏目录里只放这一个 exe，真正的启动器在 <c>LauncherUI\app</c>。
/// 它只负责带上 <c>--root</c> 把启动器拉起来，然后自己退出，不在启动器目录里解包任何东西。
/// </summary>
internal static class Program
{
    private const uint MessageBoxIconError = 0x10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    private static int Main(string[] args)
    {
        string baseDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string appDirectory = Path.Combine(baseDirectory, "LauncherUI", "app");
        string appPath = Path.Combine(appDirectory, "DNF110CNLauncherUI.exe");
        if (!File.Exists(appPath))
        {
            MessageBoxW(0, "找不到启动器程序：\n" + appPath + "\n\n请确认游戏目录下的 LauncherUI 文件夹完整。", "DNF 110CN 启动器", MessageBoxIconError);
            return 1;
        }

        try
        {
            var start = new ProcessStartInfo(appPath)
            {
                WorkingDirectory = appDirectory,
                UseShellExecute = true
            };
            bool hasRoot = args.Any(argument => argument.Equals("--root", StringComparison.OrdinalIgnoreCase))
                || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("S9A1_ROOT"));
            if (!hasRoot)
            {
                start.ArgumentList.Add("--root");
                start.ArgumentList.Add(baseDirectory);
            }
            foreach (string argument in args) start.ArgumentList.Add(argument);
            Process.Start(start);
            return 0;
        }
        catch (Exception error)
        {
            MessageBoxW(0, "启动器启动失败：" + error.Message, "DNF 110CN 启动器", MessageBoxIconError);
            return 1;
        }
    }
}
