using System.Text;

namespace S9A1.LauncherUI;

/// <summary>
/// 单机 SQLite 存档的备份与恢复。正式备份每 15 分钟自动生成一次（也可手动），
/// 放在存档同目录、最多保留 12 份；恢复前把当前存档改名成本地临时备份，临时备份保留 72 小时。
/// </summary>
internal sealed partial class LauncherForm
{
    private readonly System.Windows.Forms.Timer saveBackupTimer = new() { Interval = 15 * 60 * 1000 };
    private const int SaveBackupIntervalMinutes = 15;

    /// <summary>启动存档定时备份；进程退出时由 FormClosed 停止。</summary>
    private void StartSaveBackupTimer()
    {
        saveBackupTimer.Tick += (_, _) => AutoBackupSave();
        saveBackupTimer.Start();
    }

    /// <summary>定时备份：只在存档已存在时生成，失败不弹窗、不打断游戏。</summary>
    private void AutoBackupSave()
    {
        if (busy || IsDisposed) return;
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save) || !File.Exists(save)) return;
        try
        {
            StandaloneSaveBackup.Create(save, DateTime.Now, out _);
            StandaloneSaveBackup.CleanupTempBackups(save, DateTime.Now);
            SendState();
            SendPanelState();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
        {
            // 定时备份失败只影响自动存档，界面上的手动备份会给出具体原因。
            stage = "定时备份失败：" + error.Message;
        }
    }

    private string StandaloneSavePath()
    {
        string hostRoot = server110Status.GameDirectory;
        if (string.IsNullOrWhiteSpace(hostRoot)) return "";
        string relative = "saves/DNFLocalServer.sqlite3";
        // 与 Host 的配置顺序一致：local.json 覆盖 server.json。
        foreach (string name in new[] { "server.json", "local.json" })
        {
            string path = Path.Combine(hostRoot, "config", name);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("Storage", out var storage)
                    && storage.TryGetProperty("Sqlite", out var sqlite)
                    && sqlite.TryGetProperty("Path", out var value)
                    && value.GetString() is { Length: > 0 } configured)
                    relative = configured;
            }
            catch { }
        }
        return Path.GetFullPath(Path.Combine(hostRoot, relative));
    }

    private object StandaloneSavesView()
    {
        string save = StandaloneSavePath();
        string folder = string.IsNullOrWhiteSpace(save) ? "" : Path.GetDirectoryName(save)!;
        bool hasSave = save.Length > 0 && File.Exists(save);
        var rows = new List<object>();
        foreach (var info in StandaloneSaveBackup.ListBackups(save))
        {
            string size = info.Length < 1024 * 1024
                ? $"{info.Length / 1024.0:0.0} KB"
                : $"{info.Length / 1024.0 / 1024.0:0.0} MB";
            rows.Add(new
            {
                file = info.FullName,
                name = info.Name,
                temp = info.Name.EndsWith(StandaloneSaveBackup.TempBackupSuffix, StringComparison.OrdinalIgnoreCase),
                time = StandaloneSaveBackup.BackupTime(info).ToString("yyyy-MM-dd HH:mm:ss"),
                size
            });
        }
        bool idle = !busy && !serverChanging && !gameRunning && !serverUp;
        bool folderReady = folder.Length > 0 && Directory.Exists(folder);
        return new
        {
            account = connectAccount,
            summary = "单机 SQLite 存档",
            path = hasSave ? save : "尚未生成存档，启动服务端后会自动建库",
            canBackup = hasSave && !busy,
            canRestore = idle && rows.Count > 0,
            canOpen = folderReady,
            autoBackup = new { intervalMinutes = SaveBackupIntervalMinutes, keep = StandaloneSaveBackup.KeepBackups, tempHours = (int)StandaloneSaveBackup.TempBackupRetention.TotalHours },
            rows
        };
    }

    /// <summary>手动备份：立即生成一份正式备份，服务端运行中也可以（SQLite 在线备份）。</summary>
    private bool BackupStandaloneSave()
    {
        Refresh110Status();
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save) || !File.Exists(save))
        {
            Toast("还没有可备份的存档，先启动一次本地服务。");
            return false;
        }
        bool ok = false;
        try
        {
            string file = StandaloneSaveBackup.Create(save, DateTime.Now, out int removed);
            string cleaned = removed > 0 ? $"，已清理最旧 {removed} 份" : "";
            stage = $"已备份存档：{Path.GetFileName(file)}{cleaned}";
            Toast(stage);
            ok = true;
        }
        catch (Exception error)
        {
            stage = "备份存档失败：" + error.Message;
            Toast(stage);
        }
        SendState();
        SendPanelState();
        return ok;
    }

    /// <summary>
    /// 恢复所选备份：先用登录器自己的确认弹窗二次确认，再把当前存档改名成临时备份并复制备份到存档位置；
    /// 复制失败时把临时备份挪回去，最后删除超过 72 小时的临时备份。
    /// </summary>
    private async Task RestoreStandaloneSaveAsync(string file)
    {
        Refresh110Status();
        if (serverUp || gameRunning) { Toast("请先关闭游戏和本地服务，再恢复存档。"); return; }
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save)) { Toast("尚未找到单机存档。"); return; }
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) { ImportStandaloneSave(); return; }

        string folder = Path.GetDirectoryName(save)!;
        string chosen = Path.GetFullPath(file);
        string chosenName = Path.GetFileName(chosen);
        if (!string.Equals(Path.GetDirectoryName(chosen), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)
            || !chosenName.StartsWith(StandaloneSaveBackup.BackupPrefix, StringComparison.OrdinalIgnoreCase)
            || !chosenName.EndsWith(".backup", StringComparison.OrdinalIgnoreCase))
        {
            Toast("只能恢复存档目录里的备份。");
            return;
        }
        if (!await ConfirmAsync("恢复存档",
                $"将用所选备份覆盖当前单机存档：\n{chosenName}\n\n恢复前会把当前存档另存为临时备份，临时备份保留 72 小时。",
                "确定恢复", "取消"))
            return;
        // 弹窗期间可能已经启动服务端或游戏，再核对一次。
        Refresh110Status();
        if (serverUp || gameRunning) { Toast("服务端或游戏已启动，已取消恢复。"); return; }

        Directory.CreateDirectory(folder);
        string temporary = "";
        try
        {
            if (File.Exists(save)) temporary = StandaloneSaveBackup.MoveCurrentToTemp(save, DateTime.Now);
            DeleteSaveSidecars(save);
            File.Copy(chosen, save, overwrite: true);
        }
        catch (Exception error)
        {
            TryRestoreFromTemp(save, temporary);
            Toast("恢复存档失败：" + error.Message);
            return;
        }

        int cleaned = StandaloneSaveBackup.CleanupTempBackups(save, DateTime.Now);
        stage = $"已恢复存档：{Path.GetFileName(chosen)}"
            + (temporary.Length > 0 ? $"，当前存档已另存为 {Path.GetFileName(temporary)}" : "")
            + (cleaned > 0 ? $"，已清理 {cleaned} 份超过 72 小时的临时备份" : "");
        SendState();
        SendPanelState();
        // 确认弹窗叠在冒险工具箱上，关闭后窗口还在原页，直接看到新的临时备份。
        Toast(stage);
    }

    /// <summary>
    /// 删除所选备份：页面只在选中一行后才发消息；这里再校验一次路径，删除前二次确认。
    /// 删除正式备份和临时备份都允许，删除后列表自动刷新。
    /// </summary>
    private async Task DeleteStandaloneBackupAsync(string file)
    {
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save)) { Toast("尚未找到单机存档。"); return; }
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;
        string folder = Path.GetDirectoryName(save)!;
        string chosen = Path.GetFullPath(file);
        string name = Path.GetFileName(chosen);
        if (!string.Equals(Path.GetDirectoryName(chosen), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)
            || !name.StartsWith(StandaloneSaveBackup.BackupPrefix, StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(".backup", StringComparison.OrdinalIgnoreCase))
        {
            Toast("只能删除存档目录里的备份。");
            return;
        }
        if (!await ConfirmAsync("删除备份", $"将删除所选备份：\n{name}\n\n删除后无法恢复。", "删除", "取消")) return;
        try
        {
            File.Delete(chosen);
            foreach (string suffix in new[] { "-wal", "-shm" })
            {
                string sidecar = chosen + suffix;
                if (File.Exists(sidecar)) File.Delete(sidecar);
            }
            stage = "已删除备份：" + name;
        }
        catch (Exception error)
        {
            stage = "删除备份失败：" + error.Message;
        }
        SendState();
        SendPanelState();
        Toast(stage);
    }

    private void ImportStandaloneSave()
    {
        Refresh110Status();
        if (serverUp || gameRunning) { Toast("请先关闭游戏和本地服务，再更换存档。"); return; }
        using var dialog = new OpenFileDialog { Title = "选择要沿用的单机存档", Filter = "SQLite 存档 (*.sqlite3;*.sqlite;*.backup)|*.sqlite3;*.sqlite;*.backup|所有文件|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save)) { Toast("尚未找到单机存档。"); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        if (File.Exists(save) && !BackupStandaloneSave()) return;
        DeleteSaveSidecars(save);
        File.Copy(dialog.FileName, save, overwrite: true);
        SendState();
        SendPanelState();
        Toast("已载入所选存档。");
    }

    private void OpenStandaloneSaveFolder()
    {
        string save = StandaloneSavePath();
        if (string.IsNullOrWhiteSpace(save)) { Toast("尚未找到单机服务端。"); return; }
        OpenFolder(Path.GetDirectoryName(save)!);
    }

    private static void DeleteSaveSidecars(string save)
    {
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            string path = save + suffix;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>复制备份失败时把刚才挪走的临时备份放回原位，避免玩家同时丢掉当前存档。</summary>
    private static void TryRestoreFromTemp(string save, string temporary)
    {
        if (string.IsNullOrWhiteSpace(temporary) || !File.Exists(temporary)) return;
        try
        {
            if (!File.Exists(save)) File.Move(temporary, save);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
