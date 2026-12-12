namespace Serve100.Tests;

/// <summary>项目名到对外程序集文件名的唯一映射。</summary>
/// <remarks>
/// Host 的对外产物与进程名使用 110 标识（Serve110.Host），项目名与 artifacts 目录仍是 Serve100.Host；
/// 其余四个程序集沿用项目名。测试与构建身份校验都从这里取名字，避免各处再写一遍判断。
/// </remarks>
internal static class ProjectArtifacts
{
    internal static string AssemblyName(string project)
        => project == "Serve100.Host" ? "Serve110.Host" : project;

    internal static string AssemblyFile(string project) => AssemblyName(project) + ".dll";

    internal static string ExecutableFile(string project)
        => AssemblyName(project) + (OperatingSystem.IsWindows() ? ".exe" : "");
}
