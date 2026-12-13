namespace S9A1.LauncherUI;

/// <summary>启动器图标。编译期由 csproj 的 ApplicationIcon 写进 exe，运行时再从同一份嵌入资源取窗口图标。</summary>
internal static class LauncherIcon
{
    private const string ResourcePath = "assets/DNF.ico";

    internal static Icon? Load()
    {
        if (!LauncherUiAssets.TryGet(ResourcePath, out var bytes)) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return new Icon(stream);
        }
        catch (ArgumentException) { return null; }
    }
}
