using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace S9A1.LauncherUI;

/// <summary>
/// 单机 SQLite 存档的定时/手动备份、临时备份与轮换规则。
/// 备份放在存档同目录（<c>Server/saves</c>），命名 <c>DNFLocalServer-yyMMddHHmmss.sqlite3.backup</c>；
/// 恢复前把当前存档改名成 <c>DNFLocalServer-yyMMddHHmmss.sqlite3.temp.backup</c>，临时备份保留 72 小时。
/// 备份走 SQLite 在线备份接口，服务端运行中（WAL 模式）也能得到一致快照。
/// </summary>
internal static partial class StandaloneSaveBackup
{
    internal const int KeepBackups = 12;
    internal static readonly TimeSpan TempBackupRetention = TimeSpan.FromHours(72);
    internal const string BackupPrefix = "DNFLocalServer-";
    internal const string BackupSuffix = ".sqlite3.backup";
    internal const string TempBackupSuffix = ".sqlite3.temp.backup";
    private const string TimeFormat = "yyyyMMddHHmmss";
    /// <summary>旧版本用两位年份命名，列表还要能识别已有备份。</summary>
    private const string LegacyTimeFormat = "yyMMddHHmmss";
    private static readonly string[] TimeFormats = [TimeFormat, LegacyTimeFormat];

    [GeneratedRegex(@"^DNFLocalServer-(\d{12}|\d{14})\.sqlite3(?:\.temp)?\.backup$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupName();

    internal static string FolderFor(string savePath) => Path.GetDirectoryName(Path.GetFullPath(savePath))!;

    internal static string BackupPathFor(string savePath, DateTime now)
        => Path.Combine(FolderFor(savePath), BackupPrefix + now.ToString(TimeFormat, CultureInfo.InvariantCulture) + BackupSuffix);

    internal static string TempBackupPathFor(string savePath, DateTime now)
        => Path.Combine(FolderFor(savePath), BackupPrefix + now.ToString(TimeFormat, CultureInfo.InvariantCulture) + TempBackupSuffix);

    /// <summary>存档目录里所有 <c>.backup</c> 文件（正式备份与临时备份），按文件名里的时间从新到旧。</summary>
    internal static FileInfo[] ListBackups(string savePath)
        => string.IsNullOrWhiteSpace(savePath) ? [] : ListByPattern(FolderFor(savePath), BackupName(), "*.backup");

    /// <summary>只列正式备份（定时/手动），轮换上限按它计数。</summary>
    internal static FileInfo[] ListRegularBackups(string savePath)
        => string.IsNullOrWhiteSpace(savePath) ? [] : ListByPattern(FolderFor(savePath), RegularName(), "*.backup");

    /// <summary>恢复前留下的临时备份，按时间从新到旧。</summary>
    internal static FileInfo[] ListTempBackups(string savePath)
        => string.IsNullOrWhiteSpace(savePath) ? [] : ListByPattern(FolderFor(savePath), TempName(), "*.backup");

    [GeneratedRegex(@"^DNFLocalServer-(\d{12}|\d{14})\.sqlite3\.backup$", RegexOptions.IgnoreCase)]
    private static partial Regex RegularName();

    [GeneratedRegex(@"^DNFLocalServer-(\d{12}|\d{14})\.sqlite3\.temp\.backup$", RegexOptions.IgnoreCase)]
    private static partial Regex TempName();

    private static FileInfo[] ListByPattern(string folder, Regex pattern, string searchPattern)
    {
        if (!Directory.Exists(folder)) return [];
        // 按文件名里的时间排序，不按字符串排序：两位年份的旧备份和四位年份的新备份混在一起时，
        // 字符串顺序会把 "2026..." 排到 "2612..." 后面，轮换和列表都会错。
        return new DirectoryInfo(folder).GetFiles(searchPattern, SearchOption.TopDirectoryOnly)
            .Where(file => pattern.IsMatch(file.Name))
            .Select(file => (File: file, Time: TryParseName(file.Name, BackupName(), out var time) ? time : file.LastWriteTime))
            .OrderByDescending(row => row.Time)
            .ThenByDescending(row => row.File.Name, StringComparer.OrdinalIgnoreCase)
            .Select(row => row.File)
            .ToArray();
    }

    /// <summary>备份时间从文件名读取；读不出来时退回文件写入时间。</summary>
    internal static DateTime BackupTime(FileInfo file)
        => TryParseName(file.Name, BackupName(), out var time) ? time : file.LastWriteTime;

    internal static DateTime TempBackupTime(FileInfo file)
        => TryParseName(file.Name, TempName(), out var time) ? time : file.LastWriteTime;

    private static bool TryParseName(string name, Regex pattern, out DateTime time)
    {
        time = default;
        var match = pattern.Match(name);
        return match.Success
            && DateTime.TryParseExact(match.Groups[1].Value, TimeFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out time);
    }

    /// <summary>
    /// 用 SQLite 在线备份接口把当前存档复制成一份一致快照。服务端运行中也可以调用：
    /// 备份读的是连接视图（包含 WAL 里已提交的内容），不会把未完成的事务写进备份。
    /// 返回新备份路径，并顺带把超过 12 份的最旧备份删掉。
    /// </summary>
    internal static string Create(string savePath, DateTime now, out int removed)
    {
        if (!File.Exists(savePath)) throw new FileNotFoundException("存档文件不存在。", savePath);
        string folder = FolderFor(savePath);
        Directory.CreateDirectory(folder);

        string target = BackupPathFor(savePath, now);
        string temporary = target + ".tmp";
        try
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            OnlineBackup(savePath, temporary);
            if (!File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                throw new InvalidDataException("备份文件为空。");
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
        }
        removed = Rotate(savePath);
        return target;
    }

    private static void OnlineBackup(string savePath, string destinationPath)
    {
        // 源库用读写连接：服务端停止时最后一个连接会顺手清掉 WAL/SHM 侧车，
        // 不会在 saves 目录里留下 -wal/-shm。备份目标始终是单个 .backup 文件。
        var sourceBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = savePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 10
        };
        var destinationBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 10
        };
        using var source = new SqliteConnection(sourceBuilder.ToString());
        source.Open();
        using var destination = new SqliteConnection(destinationBuilder.ToString());
        destination.Open();
        source.BackupDatabase(destination);
    }

    /// <summary>只保留最近 <see cref="KeepBackups"/> 份正式备份，返回删除数量（临时备份不占名额）。</summary>
    internal static int Rotate(string savePath)
    {
        int removed = 0;
        foreach (var stale in ListRegularBackups(savePath).Skip(KeepBackups))
        {
            try { stale.Delete(); removed++; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    /// <summary>
    /// 恢复前把当前存档改名成临时备份，返回新的临时备份路径。
    /// 先把 WAL 内容 checkpoint 进主库，再只移走主库文件；<c>-wal</c>/<c>-shm</c> 不参与备份，直接删除。
    /// 同一个文件名已存在时直接覆盖，避免同一秒内连续恢复留下两个同名文件。
    /// </summary>
    internal static string MoveCurrentToTemp(string savePath, DateTime now)
    {
        string temporary = TempBackupPathFor(savePath, now);
        DeleteWithSidecars(temporary);
        Checkpoint(savePath);
        File.Move(savePath, temporary);
        DeleteSidecars(savePath);
        return temporary;
    }

    /// <summary>尽力把 WAL 已提交内容并回主库，保证改名后的临时备份是完整快照。</summary>
    private static void Checkpoint(string savePath)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = savePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 10 }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            command.ExecuteNonQuery();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteSidecars(string savePath)
    {
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            string path = savePath + suffix;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>删除超过 72 小时的临时备份（连带侧车），返回删除数量。</summary>
    internal static int CleanupTempBackups(string savePath, DateTime now)
    {
        int removed = 0;
        foreach (var stale in ListTempBackups(savePath))
        {
            if (now - TempBackupTime(stale) < TempBackupRetention) continue;
            try
            {
                DeleteWithSidecars(stale.FullName);
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    private static void DeleteWithSidecars(string path)
    {
        foreach (string file in new[] { path, path + "-wal", path + "-shm" })
            if (File.Exists(file)) File.Delete(file);
    }
}
