using System.Diagnostics;

namespace S9A1.LauncherUI;

internal sealed partial class LauncherForm
{
    private readonly System.Windows.Forms.Timer serverTimer = new() { Interval = 2000 };
    private bool serverUp, serverChanging;
    private readonly LauncherRunProgress runProgress = new();
    private void RefreshServerStatus()
    {
        Refresh110Status();
    }
    private string BeginRunProgress()
    {
        string path = runProgress.Begin(root); SendState(); return path;
    }
    private Task SetServerAsync(bool start) => SetServer110Async(start);
}
