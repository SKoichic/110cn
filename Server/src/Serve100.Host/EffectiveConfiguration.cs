using Microsoft.Extensions.Configuration;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

/// <summary>The one configuration order used by startup, stop requests and verification.</summary>
public sealed class EffectiveConfiguration : IDisposable
{
    public const string EnvironmentPrefix="SERVE100_NEXT_";
    public string Root {get;}
    public IConfigurationRoot Settings {get;}
    private EffectiveConfiguration(string root,IConfigurationRoot settings){Root=root;Settings=settings;}
    public static EffectiveConfiguration Load(string root)
    {
        root=Path.GetFullPath(root);
        var settings=new ConfigurationBuilder().SetBasePath(root)
            .AddJsonFile("config/server.json",optional:false,reloadOnChange:false)
            .AddJsonFile("config/local.json",optional:true,reloadOnChange:false)
            .AddEnvironmentVariables(EnvironmentPrefix).Build();
        return new(root,settings);
    }
    public string OwnedRuntimePath(string key)
    {
        string full=Path.GetFullPath(Settings[key] ?? throw new InvalidOperationException("Missing "+key),Root);
        string runtime=Path.Combine(Root,"runtime")+Path.DirectorySeparatorChar;
        var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        if(!full.StartsWith(runtime,comparison))throw new InvalidOperationException(key+" must be under Next/runtime");
        return full;
    }
    public ResourceBudgetPolicy ResourceBudget=>ResourceBudgetPolicy.ForVersion(Settings["Resources:Version"]);
    /// <summary>
    /// <c>Resources:ClientDirectory</c> 指向匹配客户端；设置了且目录里有 <c>Script.pvf</c> 时，
    /// 服务端直接读该目录的 <c>Script.pvf</c> 和同目录 <c>sk.dat</c>，不再使用 <c>Resources:Pvf</c> 的服务端副本。
    /// 未配置或客户端已不存在的旧目录回退到 <c>Resources:Pvf</c>，部署包行为不变。
    /// </summary>
    public string? ClientResourceDirectory
    {
        get
        {
            string? configured=Settings["Resources:ClientDirectory"];
            if(string.IsNullOrWhiteSpace(configured))return null;
            string directory;
            try{directory=Path.GetFullPath(configured,Root);}
            catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException){return null;}
            return File.Exists(Path.Combine(directory,"Script.pvf"))?directory:null;
        }
    }
    public string PvfPath=>ClientResourceDirectory is { } client
        ?Path.Combine(client,"Script.pvf")
        :Path.GetFullPath(Settings["Resources:Pvf"] ?? throw new InvalidOperationException("Missing Resources:Pvf"),Root);
    public string PvfProbe=>Settings["Resources:Probe"] ?? ResourceBudget.ProbeScriptPath;
    public string? ClientProfilePath=>string.IsNullOrWhiteSpace(Settings["Resources:ClientProfile"])
        ? null : Path.GetFullPath(Settings["Resources:ClientProfile"]!,Root);
    public async Task<string> RequestStopAsync(CancellationToken token=default)
    {
        string path=OwnedRuntimePath("Lifecycle:StopFile");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path,"stop\n",token);
        return path;
    }
    public void Dispose()=>(Settings as IDisposable)?.Dispose();
}
