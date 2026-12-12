using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace S9A1.LauncherUI;

/// <summary>
/// 110CN L1 资源包 MOD 管理器：支持 extend\&lt;包名&gt;\ 下的 npk\image、npk\sound、video。
/// 110CN 客户端按文件名从上到下加载 NPK 并保留第一个命中的 img 路径（原版首包为 sprite.NPK），
/// 因此已启用 MOD 的 NPK 统一命名为 !mod_001_... 排在 sprite.NPK 之前，且高 priority 编号更小。
/// </summary>
internal static class ModManager110
{
    private const string NpkPrefix = "!mod_";
    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true
    };
    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public sealed record ModPackRow(
        string Kind,
        string Id,
        string Name,
        string TypeLabel,
        string Priority,
        string Contents,
        string Description,
        bool Enabled,
        bool CanToggle,
        string? Warning,
        string Tone,
        int PriorityValue);

    public sealed record ModSnapshot(
        bool HasClient,
        string ExtendPath,
        bool NeedsApply,
        bool HasInstalledExtensions,
        string Summary,
        IReadOnlyList<string> LooseWarnings,
        IReadOnlyList<ModPackRow> Rows);

    private sealed class PackManifest
    {
        public string? Name { get; set; }
        public string? Author { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public int Priority { get; set; } = 100;
        public bool Enabled { get; set; } = true;
    }

    private sealed class ModState
    {
        public string Fingerprint { get; set; } = "";
        public List<string> InstalledImageNpks { get; set; } = [];
        public List<string> InstalledSoundNpks { get; set; } = [];
        public List<string> AddedVideos { get; set; } = [];
        public List<string> ReplacedVideos { get; set; } = [];
    }

    public static ModSnapshot Scan(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
        {
            return new ModSnapshot(
                false, "", false, false,
                "请先在首页选择 110CN 客户端目录。",
                [], []);
        }

        string fullClient = Path.GetFullPath(clientDirectory);
        string extendRoot = Path.Combine(fullClient, "extend");
        var looseWarnings = new List<string>();
        var rows = new List<ModPackRow>();

        if (File.Exists(Path.Combine(fullClient, "ImagePacks2", "NpkIndex.etc")))
            looseWarnings.Add("检测到 ImagePacks2\\NpkIndex.etc，请备份并移走后再应用图片 NPK MOD。");
        if (File.Exists(Path.Combine(fullClient, "SoundPacks", "NpkIndex.etc")))
            looseWarnings.Add("检测到 SoundPacks\\NpkIndex.etc，请备份并移走后再应用声音 NPK MOD。");

        if (Directory.Exists(extendRoot))
        {
            foreach (var file in Directory.GetFiles(extendRoot))
            {
                string fn = Path.GetFileName(file);
                if (fn.Equals(".state.json", StringComparison.OrdinalIgnoreCase)
                    || fn.Equals("extend.log", StringComparison.OrdinalIgnoreCase))
                    continue;
                looseWarnings.Add($"extend 根目录存在未识别文件：{fn}（请放进 extend\\<包名>\\npk\\image\\ 等子目录）");
            }

            foreach (var dir in Directory.GetDirectories(extendRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileName(dir);
                if (id.StartsWith('.') || id.StartsWith('_')) continue;
                if (IsReparsePoint(dir))
                {
                    looseWarnings.Add($"已忽略符号链接/目录联接：{id}");
                    continue;
                }

                var manifest = ReadManifest(dir, out string? manifestError);
                int imgCount = CountFiles(Path.Combine(dir, "npk", "image"), "*.npk");
                int sndCount = CountFiles(Path.Combine(dir, "npk", "sound"), "*.npk");
                int vidCount = CountFiles(Path.Combine(dir, "video"), "*.avi");

                var parts = new List<string>();
                if (imgCount > 0) parts.Add($"图片NPK {imgCount}");
                if (sndCount > 0) parts.Add($"声音NPK {sndCount}");
                if (vidCount > 0) parts.Add($"视频 {vidCount}");
                string contents = parts.Count > 0 ? string.Join(" · ", parts) : "暂无 L1 资源";

                string? warning = manifestError;
                if (parts.Count == 0 && warning is null)
                    warning = "未在 npk\\image、npk\\sound 或 video 中找到资源文件";

                string displayName = string.IsNullOrWhiteSpace(manifest.Name) ? id : $"{manifest.Name}（{id}）";
                string typeLabel = string.IsNullOrWhiteSpace(manifest.Version) ? "扩展包" : $"扩展包 {manifest.Version}";
                string desc = string.IsNullOrWhiteSpace(manifest.Description)
                    ? (string.IsNullOrWhiteSpace(manifest.Author) ? "L1 资源扩展包" : $"作者：{manifest.Author}")
                    : (string.IsNullOrWhiteSpace(manifest.Author) ? manifest.Description : $"{manifest.Description} · 作者：{manifest.Author}");

                rows.Add(new ModPackRow(
                    Kind: "extend",
                    Id: id,
                    Name: displayName,
                    TypeLabel: typeLabel,
                    Priority: manifest.Priority.ToString(),
                    Contents: contents,
                    Description: desc,
                    Enabled: manifest.Enabled,
                    CanToggle: true,
                    Warning: warning,
                    Tone: warning is null ? "ok" : "warn",
                    PriorityValue: manifest.Priority));
            }
        }

        // 高优先级排前面展示
        rows = rows.OrderByDescending(r => r.PriorityValue).ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList();

        var state = LoadState(fullClient);
        bool hasInstalled = state.InstalledImageNpks.Count > 0
            || state.InstalledSoundNpks.Count > 0
            || state.AddedVideos.Count > 0
            || state.ReplacedVideos.Count > 0;
        string currentFingerprint = ComputeDesiredFingerprint(fullClient, rows);
        bool needsApply = !string.Equals(state.Fingerprint, currentFingerprint, StringComparison.Ordinal);

        int enabledCount = rows.Count(r => r.Enabled);
        string summary = rows.Count == 0
            ? (hasInstalled ? "当前无扩展包，可点击「还原原版资源」清理旧产物" : "暂未发现扩展包")
            : $"扩展包 {rows.Count} 个（启用 {enabledCount} 个） · {(needsApply ? "有未应用的变更" : "扩展资源已是最新")}";

        return new ModSnapshot(true, extendRoot, needsApply, hasInstalled, summary, looseWarnings, rows);
    }

    public static void TogglePack(string clientDirectory, string packId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || string.IsNullOrWhiteSpace(packId)) return;
        string packDir = Path.Combine(Path.GetFullPath(clientDirectory), "extend", packId);
        if (!Directory.Exists(packDir) || IsReparsePoint(packDir))
            throw new DirectoryNotFoundException($"找不到扩展包目录：{packId}");

        string manifestPath = Path.Combine(packDir, "pack.json");
        var manifest = ReadManifest(packDir, out _);
        manifest.Enabled = enabled;
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, WriteJsonOptions), new UTF8Encoding(false));
    }

    public static string Apply(string clientDirectory)
    {
        string fullClient = Path.GetFullPath(clientDirectory);
        if (!Directory.Exists(fullClient)) throw new DirectoryNotFoundException("客户端目录不存在。");
        if (Local110ClientLauncher.IsClientRunning(fullClient))
            throw new InvalidOperationException("游戏正在运行，请先退出游戏后再应用 MOD。");

        var snapshot = Scan(fullClient);
        if (File.Exists(Path.Combine(fullClient, "ImagePacks2", "NpkIndex.etc"))
            || File.Exists(Path.Combine(fullClient, "SoundPacks", "NpkIndex.etc")))
            throw new InvalidOperationException("客户端存在 NpkIndex.etc，请先备份并移走后再应用 NPK 扩展包。");

        // 先还原上一轮装入的产物，确保干净
        RestoreInternal(fullClient);

        var newState = new ModState();
        var log = new StringBuilder();
        log.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Apply L1 MODs");

        string imgTargetDir = Path.Combine(fullClient, "ImagePacks2");
        string sndTargetDir = Path.Combine(fullClient, "SoundPacks");
        string vidTargetDir = Path.Combine(fullClient, "Video");
        string vidBackupDir = Path.Combine(fullClient, ".extend-video");

        var enabledPacks = snapshot.Rows
            .Where(r => r.Enabled)
            .OrderByDescending(r => r.PriorityValue)
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int imgSeq = 0, sndSeq = 0;
        foreach (var pack in enabledPacks)
        {
            string packDir = Path.Combine(fullClient, "extend", pack.Id);
            string safePack = SanitizeName(pack.Id);
            log.AppendLine($"Pack: {pack.Id} (priority={pack.PriorityValue})");

            // 图片 NPK：按高优先级编号在前，!mod_001_... 排在 sprite.NPK 之前
            string imgSrc = Path.Combine(packDir, "npk", "image");
            if (Directory.Exists(imgSrc))
            {
                Directory.CreateDirectory(imgTargetDir);
                foreach (var src in Directory.GetFiles(imgSrc, "*.npk").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    imgSeq++;
                    string destName = $"{NpkPrefix}{imgSeq:D3}_{safePack}_{SanitizeName(Path.GetFileNameWithoutExtension(src))}.npk";
                    File.Copy(src, Path.Combine(imgTargetDir, destName), overwrite: true);
                    newState.InstalledImageNpks.Add(destName);
                    log.AppendLine($"  + ImagePacks2\\{destName} <- {Path.GetFileName(src)}");
                }
            }

            // 声音 NPK
            string sndSrc = Path.Combine(packDir, "npk", "sound");
            if (Directory.Exists(sndSrc))
            {
                Directory.CreateDirectory(sndTargetDir);
                foreach (var src in Directory.GetFiles(sndSrc, "*.npk").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    sndSeq++;
                    string destName = $"{NpkPrefix}{sndSeq:D3}_{safePack}_{SanitizeName(Path.GetFileNameWithoutExtension(src))}.npk";
                    File.Copy(src, Path.Combine(sndTargetDir, destName), overwrite: true);
                    newState.InstalledSoundNpks.Add(destName);
                    log.AppendLine($"  + SoundPacks\\{destName} <- {Path.GetFileName(src)}");
                }
            }

            // 视频 AVI
            string vidSrc = Path.Combine(packDir, "video");
            if (Directory.Exists(vidSrc))
            {
                foreach (var src in Directory.GetFiles(vidSrc, "*.avi", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string rel = Path.GetRelativePath(vidSrc, src);
                    string dest = Path.Combine(vidTargetDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (File.Exists(dest) && !newState.AddedVideos.Contains(rel, StringComparer.OrdinalIgnoreCase)
                        && !newState.ReplacedVideos.Contains(rel, StringComparer.OrdinalIgnoreCase))
                    {
                        string bak = Path.Combine(vidBackupDir, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                        File.Copy(dest, bak, overwrite: true);
                        newState.ReplacedVideos.Add(rel);
                    }
                    else if (!File.Exists(dest) && !newState.AddedVideos.Contains(rel, StringComparer.OrdinalIgnoreCase))
                    {
                        newState.AddedVideos.Add(rel);
                    }
                    File.Copy(src, dest, overwrite: true);
                    log.AppendLine($"  + Video\\{rel}");
                }
            }
        }

        newState.Fingerprint = ComputeDesiredFingerprint(fullClient, snapshot.Rows);
        SaveState(fullClient, newState);
        Directory.CreateDirectory(Path.Combine(fullClient, "extend"));
        File.WriteAllText(Path.Combine(fullClient, "extend", "extend.log"), log.ToString(), new UTF8Encoding(false));

        return $"MOD 已应用：图片 NPK {newState.InstalledImageNpks.Count} 个，声音 NPK {newState.InstalledSoundNpks.Count} 个，视频 {newState.AddedVideos.Count + newState.ReplacedVideos.Count} 个。";
    }

    public static string Restore(string clientDirectory)
    {
        string fullClient = Path.GetFullPath(clientDirectory);
        if (!Directory.Exists(fullClient)) throw new DirectoryNotFoundException("客户端目录不存在。");
        if (Local110ClientLauncher.IsClientRunning(fullClient))
            throw new InvalidOperationException("游戏正在运行，请先退出游戏后再还原原版资源。");

        RestoreInternal(fullClient);
        return "已还原原版客户端资源（extend\\ 中的 MOD 原文件已保留）。";
    }

    private static void RestoreInternal(string fullClient)
    {
        var state = LoadState(fullClient);
        string imgDir = Path.Combine(fullClient, "ImagePacks2");
        string sndDir = Path.Combine(fullClient, "SoundPacks");
        string vidDir = Path.Combine(fullClient, "Video");
        string vidBak = Path.Combine(fullClient, ".extend-video");

        foreach (var name in state.InstalledImageNpks)
            TryDelete(Path.Combine(imgDir, name));
        foreach (var name in state.InstalledSoundNpks)
            TryDelete(Path.Combine(sndDir, name));
        foreach (var rel in state.AddedVideos)
            TryDelete(Path.Combine(vidDir, rel));
        foreach (var rel in state.ReplacedVideos)
        {
            string bak = Path.Combine(vidBak, rel);
            string dest = Path.Combine(vidDir, rel);
            if (File.Exists(bak))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(bak, dest, overwrite: true);
                TryDelete(bak);
            }
        }

        SaveState(fullClient, new ModState());
    }

    private static string ComputeDesiredFingerprint(string fullClient, IReadOnlyList<ModPackRow> rows)
    {
        var sb = new StringBuilder();
        foreach (var r in rows.Where(x => x.Enabled).OrderByDescending(x => x.PriorityValue).ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(r.Id).Append('|').Append(r.PriorityValue).Append('\n');
            string packDir = Path.Combine(fullClient, "extend", r.Id);
            foreach (var sub in new[] { Path.Combine("npk", "image"), Path.Combine("npk", "sound"), "video" })
            {
                string subDir = Path.Combine(packDir, sub);
                if (!Directory.Exists(subDir)) continue;
                foreach (var f in Directory.GetFiles(subDir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(f);
                    sb.Append(sub).Append('/').Append(Path.GetRelativePath(subDir, f))
                        .Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static PackManifest ReadManifest(string packDir, out string? error)
    {
        error = null;
        string path = Path.Combine(packDir, "pack.json");
        if (!File.Exists(path)) return new PackManifest();
        try
        {
            return JsonSerializer.Deserialize<PackManifest>(File.ReadAllText(path), ReadJsonOptions) ?? new PackManifest();
        }
        catch (Exception ex)
        {
            error = "pack.json 解析失败：" + ex.Message;
            return new PackManifest();
        }
    }

    private static ModState LoadState(string fullClient)
    {
        string path = Path.Combine(fullClient, "extend", ".state.json");
        if (!File.Exists(path)) return new ModState();
        try { return JsonSerializer.Deserialize<ModState>(File.ReadAllText(path), ReadJsonOptions) ?? new ModState(); }
        catch { return new ModState(); }
    }

    private static void SaveState(string fullClient, ModState state)
    {
        string extendDir = Path.Combine(fullClient, "extend");
        if (!Directory.Exists(extendDir)) return;
        File.WriteAllText(Path.Combine(extendDir, ".state.json"), JsonSerializer.Serialize(state, WriteJsonOptions), new UTF8Encoding(false));
    }

    private static int CountFiles(string dir, string pattern)
        => Directory.Exists(dir) ? Directory.GetFiles(dir, pattern, SearchOption.AllDirectories).Length : 0;

    private static bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static string SanitizeName(string input)
        => Regex.Replace(input, @"[^a-zA-Z0-9._-]+", "_").Trim('_');

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
