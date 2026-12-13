namespace S9A1.LauncherUI;

/// <summary>
/// 启动器图标。单一文件构建从嵌入资源取；分散构建的界面资源在 <c>LauncherUI\ui</c>，从那里读；
/// 都取不到时退回 exe 自带的图标，保证窗口和任务栏一定有图标。
/// </summary>
internal static class LauncherIcon
{
    private const string ResourcePath = "assets/DNF.ico";

    internal static Icon? Load()
    {
        if (LauncherUiAssets.TryGet(ResourcePath, out var bytes) && FromBytes(bytes) is { } embedded) return embedded;
        if (FromFile(Path.Combine(LauncherPaths.UiPath, ResourcePath.Replace('/', Path.DirectorySeparatorChar))) is { } loose) return loose;
        return FromExecutable();
    }

    private static Icon? FromBytes(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return new Icon(stream);
        }
        catch (ArgumentException) { return null; }
    }

    private static Icon? FromFile(string path)
    {
        try
        {
            return File.Exists(path) ? new Icon(path) : null;
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static Icon? FromExecutable()
    {
        try
        {
            return Environment.ProcessPath is { Length: > 0 } executable
                ? Icon.ExtractAssociatedIcon(executable)
                : null;
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
    }
}
