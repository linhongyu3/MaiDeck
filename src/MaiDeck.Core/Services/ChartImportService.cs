using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>
/// Self-made chart import pipeline: upload -> analyze -> commit -> list / remove.
///
/// Only writes inside <c>StreamingAssets/A002</c> (plus data/staging and data/manifest.json).
/// Never touches A000/A001 or AquaMai configuration.
///
/// Bullet points verified against the decompiled game:
///  * jacket LocalAssets filename is based on <c>musicId % 10000</c>, so both the full id and
///    the alias are written; we skip candidate ids whose alias would collide with an official
///    song / jacket so no official cover is ever overridden;
///  * <c>cueName.id</c> is the audio source song's cue id (SoundData/music{cue:06}.awb), not
///    the new music id; audio is reused by reference only;
///  * eventName 1 = always open, lockType 0; Re:MASTER uses subLockType 0 + subEventName 1;
///    bpm is written as an integer; AddVersion 27 MAGiCAL / version 27000; movieName 0.
/// </summary>
public sealed class ChartImportService
{
    public const int MaxUploadBytes = 80 * 1024 * 1024;
    private const long MaxExtractTotalBytes = 160L * 1024 * 1024;
    private const int MaxZipEntries = 4000;
    private const int ConverterTimeoutMs = 120_000;

    private static readonly Regex TokenRegex = new("^[a-f0-9]{32}$", RegexOptions.Compiled);
    private static readonly Regex MusicDirRegex = new(@"^music(\d{1,9})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg" };
    // Formats our bundled MaiAudioConvert helper can decode (Windows Media Foundation + NAudio).
    private static readonly string[] ConvertibleAudioExts = { ".mp3", ".wav", ".m4a", ".aac", ".wma" };

    private readonly string _streamingAssets;
    private readonly string _dataDir;
    private readonly string _assetsDir;
    private readonly string _converterPath;
    private readonly string _audioConverterPath;
    private readonly string _audioTemplatePath;
    private readonly Catalog _catalog;
    private readonly string _customRoot;
    private readonly string _manifestPath;
    private readonly string _stagingRoot;
    private readonly object _lock = new();
    private ImportConverterInfo? _converterInfo;
    private readonly byte[]? _defaultCoverBytes;

    public ChartImportService(string streamingAssets, string dataDir, string assetsDir, Catalog catalog, string? converterPath = null, byte[]? defaultCoverBytes = null, string? audioConverterPath = null, string? audioTemplatePath = null)
    {
        _streamingAssets = Path.GetFullPath(streamingAssets);
        _dataDir = Path.GetFullPath(dataDir);
        _assetsDir = Path.GetFullPath(assetsDir);
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _defaultCoverBytes = defaultCoverBytes is { Length: > 0 } ? defaultCoverBytes : null;
        _converterPath = converterPath is not null
            ? Path.GetFullPath(converterPath)
            : Path.Combine(Directory.GetParent(_assetsDir)?.FullName ?? _assetsDir, "vendor", "MuConvert", "MuConvert.exe");
        var vendorRoot = Directory.GetParent(_assetsDir)?.FullName ?? _assetsDir;
        _audioConverterPath = audioConverterPath is not null
            ? Path.GetFullPath(audioConverterPath)
            : Path.Combine(vendorRoot, "vendor", "MaiAudioConvert", "MaiAudioConvert.exe");
        _audioTemplatePath = audioTemplatePath is not null
            ? Path.GetFullPath(audioTemplatePath)
            : Path.Combine(Path.GetDirectoryName(_audioConverterPath) ?? "", "nopreview.acb");
        _customRoot = Path.Combine(_streamingAssets, GamePaths.CustomDataDir);
        _manifestPath = Path.Combine(_dataDir, "manifest.json");
        _stagingRoot = Path.Combine(_dataDir, "staging");
        Directory.CreateDirectory(_stagingRoot);
    }

    // =====================================================================
    //  Converter
    // =====================================================================

    public ImportConverterInfo ConverterInfo()
    {
        if (_converterInfo is not null) return _converterInfo;
        var info = new ImportConverterInfo { Available = false, Path = _converterPath, License = "LGPL-3.0" };
        try
        {
            if (!File.Exists(_converterPath))
            {
                info.Error = "未找到 vendor/MuConvert/MuConvert.exe";
                _converterInfo = info;
                return info;
            }
            var (exit, stdout, stderr) = RunProcess(_converterPath, new[] { "--version" }, Path.GetDirectoryName(_converterPath)!, 15_000);
            var all = (stdout + "\n" + stderr).Trim();
            var m = Regex.Match(all, @"(\d+\.\d+\.\d+)");
            if (exit == 0 && m.Success)
            {
                info.Available = true;
                info.Version = m.Groups[1].Value;
            }
            else
            {
                info.Error = "MuConvert --version 失败：" + Tail(all, 200);
                info.Version = m.Success ? m.Groups[1].Value : null;
            }
        }
        catch (Exception ex)
        {
            info.Error = "检测 MuConvert 失败：" + ex.Message;
        }
        _converterInfo = info;
        return info;
    }

    private static string Tail(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Trim();
        return s.Length <= max ? s : s[^max..];
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, IEnumerable<string> args, string workingDir, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"MuConvert 超时（>{timeoutMs / 1000}s）");
        }
        proc.WaitForExit();
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    // =====================================================================
    //  Upload
    // =====================================================================

    public string Upload(string filename, byte[] raw)
    {
        if (raw is null || raw.Length == 0) throw new ImportException("BAD_REQUEST", "上传内容为空", 400);
        if (raw.Length > MaxUploadBytes) throw new ImportException("PAYLOAD_TOO_LARGE", "上传内容过大（上限 80 MB）", 413);
        var name = Path.GetFileName((filename ?? "").Replace('\\', '/').Trim());
        if (string.IsNullOrWhiteSpace(name)) name = "chart.zip";
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is not (".zip" or ".txt" or ".ma2"))
            throw new ImportException("UNSUPPORTED_FILE", "仅支持 .zip、.txt（maidata.txt）或 .ma2 文件", 400);

        var token = NewToken();
        var dir = Path.Combine(_stagingRoot, token);
        Directory.CreateDirectory(dir);
        var kind = ext.TrimStart('.');
        var sourceName = kind == "zip" ? "source.zip" : kind == "txt" ? "source.txt" : "source.ma2";
        ImportStore.WriteAtomicBytes(Path.Combine(dir, sourceName), raw);
        var meta = new StagingMeta
        {
            Token = token,
            SourceName = name,
            Kind = kind,
            UploadedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
            Size = raw.Length,
            Prepared = false,
        };
        ImportStore.WriteAtomic(Path.Combine(dir, "meta.json"), ImportStore.Serialize(meta));
        return token;
    }

    private static string NewToken()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    // =====================================================================
    //  Analyze
    // =====================================================================

    public ImportAnalysis Analyze(string? token = null, string? path = null)
    {
        string stageDir;
        StagingMeta meta;
        if (!string.IsNullOrWhiteSpace(path))
        {
            (token, meta) = StageFromPath(path!);
            stageDir = Path.Combine(_stagingRoot, token);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(token) || !TokenRegex.IsMatch(token))
                throw new ImportException("BAD_REQUEST", "缺少或无效的 token / path", 400);
            stageDir = Path.Combine(_stagingRoot, token);
            meta = ImportStore.TryRead<StagingMeta>(Path.Combine(stageDir, "meta.json"), out _)
                   ?? throw new ImportException("STAGING_NOT_FOUND", "暂存的谱面包不存在或已过期，请重新上传或读取", 404);
            if (meta.Prepared)
            {
                var cached = ImportStore.TryRead<StagingState>(Path.Combine(stageDir, "state.json"), out _);
                if (cached is not null && cached.Charts.Count > 0)
                    return BuildAnalysis(cached);
            }
        }

        try
        {
            // 1) materialise the package folder
            var packageDir = Path.Combine(stageDir, "package");
            var hasAudio = false;
            if (meta.Kind == "dir")
            {
                hasAudio = HasAudioFiles(packageDir) || meta.HasAudioHint;
            }
            else
            {
                if (Directory.Exists(packageDir)) SafeDeleteDir(packageDir);
                Directory.CreateDirectory(packageDir);
                var sourceName = meta.Kind == "zip" ? "source.zip" : meta.Kind == "txt" ? "source.txt" : "source.ma2";
                var sourcePath = Path.Combine(stageDir, sourceName);
                if (!File.Exists(sourcePath)) throw new ImportException("STAGING_NOT_FOUND", "暂存的源文件不存在，请重新上传", 404);
                if (meta.Kind == "zip")
                {
                    hasAudio = ExtractZip(sourcePath, packageDir);
                }
                else if (meta.Kind == "txt")
                {
                    File.Copy(sourcePath, Path.Combine(packageDir, "maidata.txt"), overwrite: true);
                }
                else
                {
                    File.Copy(sourcePath, Path.Combine(packageDir, Path.GetFileName(meta.SourceName)), overwrite: true);
                }
            }
            hasAudio = hasAudio || HasAudioFiles(packageDir);

            var workDir = Path.Combine(stageDir, "work");
            if (Directory.Exists(workDir)) SafeDeleteDir(workDir);
            Directory.CreateDirectory(workDir);

            // 2) detect format
            var maidataPath = FindMaidata(packageDir);
            StagingState state;
            if (maidataPath is not null)
                state = PrepareSimai(stageDir, packageDir, workDir, maidataPath, meta);
            else
            {
                var ma2Files = Directory.EnumerateFiles(packageDir, "*.ma2", SearchOption.AllDirectories)
                    .Where(p => !ImportUtil.IsJunkRelativePath(Path.GetRelativePath(packageDir, p)))
                    .OrderBy(p => p, StringComparer.Ordinal).ToList();
                if (ma2Files.Count == 0)
                    throw new ImportException("IMPORT_ERROR", "未在包内找到 maidata.txt 或 .ma2 谱面文件。请确认这是 Simai 或 MA2 自制谱包。", 422);
                state = PrepareMa2(stageDir, packageDir, ma2Files, meta);
            }

            // Keep a convertible audio file from the package so it can be transcoded to ACB/AWB at commit time.
            var stagedAudioRel = FindStagedAudioFile(packageDir);
            state.HasAudio = stagedAudioRel is not null;
            state.AudioFile = stagedAudioRel is null ? null : "package/" + stagedAudioRel.Replace('\\', '/');
            if (hasAudio && stagedAudioRel is null)
                state.Warnings.Add("包内检测到音频文件，但格式暂不支持自动转码（支持 mp3 / wav / m4a / aac / wma）；请在下一步选择一首游戏内歌曲作为音源。");
            state.Token = token!;
            state.SourceName = meta.SourceName;

            // 3) jacket
            var jacket = PickAndStageJacket(stageDir, packageDir);
            state.JacketExt = jacket;

            if (state.Charts.Count == 0)
                throw new ImportException("IMPORT_ERROR", "解析完成但没有可导入的难度谱面。请检查谱面包内容是否完整。", 422);

            // 4) persist state + meta
            ImportStore.WriteAtomic(Path.Combine(stageDir, "state.json"), ImportStore.Serialize(state));
            meta.Prepared = true;
            ImportStore.WriteAtomic(Path.Combine(stageDir, "meta.json"), ImportStore.Serialize(meta));
            return BuildAnalysis(state);
        }
        catch (ImportException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ImportException("IMPORT_ERROR", "解析谱面包失败：" + ex.Message, 422);
        }
    }

    private ImportAnalysis BuildAnalysis(StagingState state)
    {
        var analysis = new ImportAnalysis
        {
            Token = state.Token,
            SourceType = state.SourceType,
            SourceName = state.SourceName,
            Title = state.Title,
            Artist = state.Artist,
            Designer = state.Designer,
            Bpm = state.Bpm,
            JacketUrl = state.JacketExt is null ? null : $"/api/import/staging/{state.Token}/jacket",
            HasAudio = state.HasAudio && state.AudioFile is not null,
            AudioFile = state.AudioFile is null ? null : Path.GetFileName(state.AudioFile),
            Warnings = state.Warnings.ToList(),
            Errors = new List<string>(),
        };
        foreach (var c in state.Charts.OrderBy(c => c.DifficultyIndex))
        {
            analysis.Charts.Add(new ImportAnalysisChart
            {
                DifficultyIndex = c.DifficultyIndex,
                Difficulty = Catalog.DifficultyNames[Math.Clamp(c.DifficultyIndex, 0, 4)],
                MaidataLevel = c.MaidataLevel,
                Notes = c.Notes,
                Constant = c.Constant,
                SourceFile = c.SourceFile,
                Included = true,
            });
        }
        return analysis;
    }

    // ---------------------------------------------------------------- staging from a local path

    private (string Token, StagingMeta Meta) StageFromPath(string rawPath)
    {
        string full;
        try { full = Path.GetFullPath((rawPath ?? "").Trim().Trim('"').Trim()); }
        catch (Exception ex) { throw new ImportException("BAD_REQUEST", "路径无效：" + ex.Message, 400); }

        if (Directory.Exists(full))
        {
            var token = NewToken();
            var dir = Path.Combine(_stagingRoot, token);
            var pkg = Path.Combine(dir, "package");
            Directory.CreateDirectory(pkg);
            var sourceName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "chart";
            CopyDirectorySnapshot(full, pkg, out var hasAudioHint);
            var meta = new StagingMeta
            {
                Token = token,
                SourceName = sourceName,
                Kind = "dir",
                UploadedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                Size = 0,
                Prepared = false,
                HasAudioHint = hasAudioHint,
            };
            ImportStore.WriteAtomic(Path.Combine(dir, "meta.json"), ImportStore.Serialize(meta));
            return (token, meta);
        }

        if (!File.Exists(full))
            throw new ImportException("NOT_FOUND", $"本机路径不存在：{full}", 404);

        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (ext is not (".zip" or ".txt" or ".ma2"))
            throw new ImportException("UNSUPPORTED_FILE", "仅支持文件夹、.zip、.txt（maidata.txt）或 .ma2", 400);
        var info = new FileInfo(full);
        if (info.Length > MaxUploadBytes)
            throw new ImportException("PAYLOAD_TOO_LARGE", "谱面包过大（上限 80 MB）", 413);
        var token2 = NewToken();
        var dir2 = Path.Combine(_stagingRoot, token2);
        Directory.CreateDirectory(dir2);
        var kind = ext.TrimStart('.');
        var destName = kind == "zip" ? "source.zip" : kind == "txt" ? "source.txt" : "source.ma2";
        File.Copy(full, Path.Combine(dir2, destName), overwrite: true);
        var meta2 = new StagingMeta
        {
            Token = token2,
            SourceName = Path.GetFileName(full),
            Kind = kind,
            UploadedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"),
            Size = info.Length,
            Prepared = false,
        };
        ImportStore.WriteAtomic(Path.Combine(dir2, "meta.json"), ImportStore.Serialize(meta2));
        return (token2, meta2);
    }

    private static void CopyDirectorySnapshot(string srcRoot, string destRoot, out bool hasAudio)
    {
        hasAudio = false;
        long total = 0;
        var src = Path.GetFullPath(srcRoot);
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            if (ImportUtil.IsJunkRelativePath(rel)) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var isAudio = ImportUtil.AudioExtensions.Contains(ext);
            if (isAudio) hasAudio = true;
            if (isAudio)
            {
                if (!ConvertibleAudioExts.Contains(ext)) continue;
            }
            else
            {
                if (ext is ".mp4" or ".avi" or ".mov" or ".mkv" or ".webm") continue;
                if (ext is not (".txt" or ".ma2" or ".xml" or ".png" or ".jpg" or ".jpeg" or ".json" or ".md")) continue;
            }
            var fi = new FileInfo(file);
            if (fi.Length > (isAudio ? 60L : 20L) * 1024 * 1024) continue;
            total += fi.Length;
            if (total > MaxExtractTotalBytes) throw new ImportException("IMPORT_ERROR", "谱面包过大（解包后超过 160 MB 限制）", 413);
            if (!ImportUtil.IsSafeRelative(rel)) continue;
            var target = Path.Combine(destRoot, rel);
            if (!ImportUtil.IsWithin(destRoot, target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static bool ExtractZip(string zipPath, string destDir)
    {
        var hasAudio = false;
        long total = 0;
        var entries = 0;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (++entries > MaxZipEntries) throw new ImportException("IMPORT_ERROR", "zip 内文件数量过多，已拒绝解包", 422);
            var rel = ImportUtil.NormalizeRelative(entry.FullName);
            if (string.IsNullOrEmpty(rel) || rel.EndsWith('/')) continue;
            if (ImportUtil.IsJunkRelativePath(rel)) continue;
            if (!ImportUtil.IsSafeRelative(rel)) throw new ImportException("IMPORT_ERROR", "zip 内包含不安全的路径：" + entry.FullName, 422);
            var ext = Path.GetExtension(rel).ToLowerInvariant();
            var isAudio = ImportUtil.AudioExtensions.Contains(ext);
            if (isAudio) hasAudio = true;
            if (isAudio)
            {
                if (!ConvertibleAudioExts.Contains(ext)) continue;
            }
            else
            {
                if (ext is ".mp4" or ".avi" or ".mov" or ".mkv" or ".webm") continue;
                if (ext is not (".txt" or ".ma2" or ".xml" or ".png" or ".jpg" or ".jpeg" or ".json" or ".md")) continue;
            }
            if (entry.Length > (isAudio ? 60L : 30L) * 1024 * 1024) continue;
            total += entry.Length;
            if (total > MaxExtractTotalBytes) throw new ImportException("IMPORT_ERROR", "谱面包解包后过大（超过 160 MB 限制）", 413);
            var target = Path.Combine(destDir, rel);
            if (!ImportUtil.IsWithin(destDir, target)) throw new ImportException("IMPORT_ERROR", "zip 内包含不安全的路径：" + entry.FullName, 422);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.Open())
            using (var output = File.Create(target))
                input.CopyTo(output);
        }
        return hasAudio;
    }

    private static double? ExtractFirstBpm(string? inote)
    {
        if (string.IsNullOrEmpty(inote)) return null;
        var m = Regex.Match(inote, @"\((\d+(?:\.\d+)?)\)");
        if (!m.Success) return null;
        return double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 20 && v <= 1000 ? v : null;
    }

    /// <summary>Simai &amp;first: seconds to crop from the start of the package audio.</summary>
    private static double ParseFirstSeconds(SimaiMaidata md)
    {
        var raw = md.GetClean("first");
        if (raw.Length == 0) return 0;
        return double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= -10 and <= 10 ? v : 0;
    }

    /// <summary>All alias numbers that already have a SoundData/music{num}.acb pair in any data dir.</summary>
    private HashSet<int> OfficialAudioAliases()
    {
        var set = new HashSet<int>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(_streamingAssets, "A???"))
            {
                var sd = Path.Combine(dir, "SoundData");
                if (!Directory.Exists(sd)) continue;
                foreach (var f in Directory.EnumerateFiles(sd, "music??????.acb"))
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    if (name.Length == 11 && int.TryParse(name.AsSpan(5), out var n)) set.Add(n);
                }
            }
        }
        catch
        {
            // best effort: at least the manifest / catalog checks remain
        }
        return set;
    }

    private static bool HasAudioFiles(string packageDir)
    {
        try
        {
            return Directory.EnumerateFiles(packageDir, "*", SearchOption.AllDirectories)
                .Any(p => ImportUtil.AudioExtensions.Contains(Path.GetExtension(p).ToLowerInvariant()));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Pick the best convertible audio file in the extracted package, relative to packageDir.</summary>
    private static string? FindStagedAudioFile(string packageDir)
    {
        try
        {
            var candidates = Directory.EnumerateFiles(packageDir, "*", SearchOption.AllDirectories)
                .Where(p => !ImportUtil.IsJunkRelativePath(Path.GetRelativePath(packageDir, p)))
                .Where(p => ConvertibleAudioExts.Contains(Path.GetExtension(p).ToLowerInvariant()))
                .Where(p =>
                {
                    try { return new FileInfo(p).Length is > 0 and <= 60L * 1024 * 1024; }
                    catch { return false; }
                })
                .Select(p => Path.GetRelativePath(packageDir, p))
                .ToList();
            if (candidates.Count == 0) return null;
            int Score(string rel)
            {
                var stem = Path.GetFileNameWithoutExtension(rel).ToLowerInvariant();
                var nameScore = stem is "track" or "audio" or "song" or "music" or "bgm" or "main" ? 0 : 1;
                var extScore = Array.IndexOf(ConvertibleAudioExts, Path.GetExtension(rel).ToLowerInvariant());
                if (extScore < 0) extScore = 99;
                var depth = rel.Count(c => c == Path.DirectorySeparatorChar);
                return nameScore * 1000 + extScore * 100 + depth;
            }
            return candidates.OrderBy(Score).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).First();
        }
        catch
        {
            return null;
        }
    }

    private static string? FindMaidata(string packageDir)
    {
        var candidates = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(packageDir, "*.txt", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(packageDir, f);
                if (ImportUtil.IsJunkRelativePath(rel)) continue;
                candidates.Add(f);
            }
        }
        catch
        {
            return null;
        }
        if (candidates.Count == 0) return null;
        // 1) explicit maidata.txt (prefer shallowest)
        var named = candidates.Where(p => Path.GetFileName(p).Equals("maidata.txt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).FirstOrDefault();
        if (named is not null) return named;
        // 2) any txt that looks like maidata
        foreach (var p in candidates.OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)))
        {
            try
            {
                var head = ImportUtil.ReadTextFile(p);
                if (head.Contains("&inote_", StringComparison.OrdinalIgnoreCase) || head.Contains("&title", StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            catch
            {
                // skip unreadable
            }
        }
        return null;
    }

    // =====================================================================
    //  Simai -> MA2 (via bundled MuConvert)
    // =====================================================================

    private StagingState PrepareSimai(string stageDir, string packageDir, string workDir, string maidataPath, StagingMeta meta)
    {
        var text = ImportUtil.ReadTextFile(maidataPath);
        var md = SimaiMaidataParser.Parse(text);
        var levels = md.InoteLevels;
        if (levels.Count == 0) throw new ImportException("IMPORT_ERROR", "maidata.txt 中没有找到 &inote_N 谱面内容", 422);
        var maps = SimaiMaidataParser.MapLevels(levels);
        var mapped = maps.Where(m => m.DifficultyIndex >= 0).OrderBy(m => m.MaidataLevel).ToList();
        if (mapped.Count == 0) throw new ImportException("IMPORT_ERROR", "maidata 中的难度无法映射到游戏难度（BASIC–Re:MASTER）", 422);

        var ci = ConverterInfo();
        if (!ci.Available)
            throw new ImportException("CONVERTER_UNAVAILABLE", "Simai 转 MA2 的转换器 MuConvert 不可用：" + (ci.Error ?? "未知原因") + "。你仍可导入已转换好的 MA2 谱面包。", 422);

        var bpm = SimaiMaidataParser.ParseFirstNumber(md.Get("bpm") ?? md.Get("wholebpm"));
        var bpmFromChart = false;
        if (bpm is null)
        {
            bpm = ExtractFirstBpm(md.GetInote(mapped[0].MaidataLevel));
            bpmFromChart = bpm is not null;
        }
        var firstSeconds = ParseFirstSeconds(md);
        var mdDesigner = md.Designer ?? md.GetClean("design") ?? md.GetClean("designer");
        if (string.IsNullOrWhiteSpace(mdDesigner)) mdDesigner = null;
        var state = new StagingState
        {
            SourceType = "simai",
            Title = md.Title ?? ImportUtil.TitleFromSourceName(meta.SourceName),
            Artist = md.Artist ?? "",
            Designer = mdDesigner ?? md.Title ?? ImportUtil.TitleFromSourceName(meta.SourceName),
            Bpm = bpm,
            First = firstSeconds,
        };
        if (md.Title is null) state.Warnings.Add("maidata 缺少 &title，已使用文件名/包名作为曲名，请在下一步确认");
        if (bpm is null) state.Warnings.Add("maidata 缺少 &bpm，请在下一步填写 BPM");
        else if (bpmFromChart) state.Warnings.Add($"maidata 缺少 &bpm，已使用谱面开头的 BPM {bpm.Value.ToString("0.##", CultureInfo.InvariantCulture)}，请确认");
        foreach (var m in maps.Where(m => m.DifficultyIndex < 0))
            state.Warnings.Add($"&inote_{m.MaidataLevel} 的难度无法映射到游戏难度，已跳过");
        foreach (var m in mapped.Where(m => m.Kind == "fallback"))
            state.Warnings.Add($"&inote_{m.MaidataLevel} 使用了非常规难度编号，已按 {Catalog.DifficultyNames[m.DifficultyIndex]} 处理，请确认");
        foreach (var m in mapped.Where(m => m.Kind is "mcm7" or "mcm8" or "mcm0"))
            state.Warnings.Add($"&inote_{m.MaidataLevel} 为非标准难度编号，已映射为 {Catalog.DifficultyNames[m.DifficultyIndex]}");

        // Copy maidata.txt into the work folder and convert there (MuConvert writes lv_N.ma2 next to the input).
        var workMaidata = Path.Combine(workDir, "maidata.txt");
        File.Copy(maidataPath, workMaidata, overwrite: true);
        var levelsArg = string.Join(",", mapped.Select(m => m.MaidataLevel.ToString(CultureInfo.InvariantCulture)));
        int exit;
        string stdout, stderr;
        try
        {
            (exit, stdout, stderr) = RunProcess(_converterPath, new[] { workMaidata, "-l", levelsArg }, workDir, ConverterTimeoutMs);
        }
        catch (TimeoutException ex)
        {
            throw new ImportException("IMPORT_ERROR", ex.Message, 422);
        }
        catch (Exception ex)
        {
            throw new ImportException("IMPORT_ERROR", "启动 MuConvert 失败：" + ex.Message, 422);
        }
        if (exit != 0)
        {
            var detail = Tail(stderr + "\n" + stdout, 800);
            throw new ImportException("IMPORT_ERROR", $"MuConvert 转换失败（退出码 {exit}）：{detail}", 422);
        }

        foreach (var m in mapped)
        {
            var file = Path.Combine(workDir, $"lv_{m.MaidataLevel}.ma2");
            if (!File.Exists(file))
            {
                // Some maidata may map inote_N to a different output name; look for any lv_*.ma2 we have not consumed yet.
                throw new ImportException("IMPORT_ERROR", $"MuConvert 没有生成 &inote_{m.MaidataLevel} 对应的 lv_{m.MaidataLevel}.ma2。{Tail(stderr, 300)}", 422);
            }
            var ma2Text = ImportUtil.ReadTextFile(file);
            var info = Ma2Notes.Inspect(ma2Text);
            var (notes, source, warns) = Ma2Notes.Resolve(info, $"lv_{m.MaidataLevel}.ma2");
            state.Warnings.AddRange(warns);
            if (notes <= 0)
            {
                state.Warnings.Add($"lv_{m.MaidataLevel}.ma2 未识别到音符，已跳过该难度");
                continue;
            }
            var lvRaw = md.GetLevelRaw(m.MaidataLevel);
            var constant = SimaiMaidataParser.ParseConstant(lvRaw);
            if (constant is null)
                state.Warnings.Add($"&lv_{m.MaidataLevel} 缺失或无法解析，请手动填写定数");
            state.Charts.Add(new StagingChart
            {
                SourceFile = "work/lv_" + m.MaidataLevel.ToString(CultureInfo.InvariantCulture) + ".ma2",
                DifficultyIndex = m.DifficultyIndex,
                MaidataLevel = m.MaidataLevel,
                Constant = constant,
                Notes = notes,
                Designer = md.GetChartDesigner(m.MaidataLevel) ?? mdDesigner,
            });
        }
        state.Charts = state.Charts.OrderBy(c => c.DifficultyIndex).ToList();
        return state;
    }

    // =====================================================================
    //  MA2 package
    // =====================================================================

    private StagingState PrepareMa2(string stageDir, string packageDir, List<string> ma2Files, StagingMeta meta)
    {
        var state = new StagingState { SourceType = "ma2" };
        Ma2MusicXmlInfo? xml = null;
        var xmlPath = Directory.EnumerateFiles(packageDir, "Music.xml", SearchOption.AllDirectories)
            .Where(p => !ImportUtil.IsJunkRelativePath(Path.GetRelativePath(packageDir, p)))
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).FirstOrDefault();
        if (xmlPath is not null) xml = Ma2MusicXmlParser.TryParse(xmlPath, state.Warnings);

        // Map by Music.xml note paths first
        var usedIndexes = new HashSet<int>();
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (xml is not null)
        {
            foreach (var n in xml.Notes)
            {
                if (n.Index is < 0 or > 4) continue;
                if (string.IsNullOrWhiteSpace(n.Path)) continue;
                var bn = Path.GetFileName(n.Path.Replace('\\', '/'));
                if (!string.IsNullOrEmpty(bn) && !byPath.ContainsKey(bn)) byPath[bn] = n.Index;
            }
        }

        var selected = new List<(string File, int Index, Ma2MusicXmlNote? Note, double? Constant)>();
        var unsuffixed = new List<string>();
        foreach (var file in ma2Files)
        {
            var bn = Path.GetFileName(file);
            int? idx = null;
            if (byPath.TryGetValue(bn, out var xi)) idx = xi;
            if (idx is null) idx = Ma2FileName.DifficultyFromName(file);
            if (idx is null) { unsuffixed.Add(file); continue; }
            if (idx is < 0 or > 4) continue;
            if (!usedIndexes.Add(idx.Value))
            {
                state.Warnings.Add($"多个 MA2 文件指向难度 {Catalog.DifficultyNames[idx.Value]}，仅采用第一个：{bn}");
                continue;
            }
            Ma2MusicXmlNote? note = xml?.Notes.FirstOrDefault(n => n.Index == idx.Value);
            selected.Add((file, idx.Value, note, note?.Constant));
        }

        // Unsuffixed files: single file -> MASTER; multiple -> first free slots with a warning
        if (unsuffixed.Count > 0)
        {
            foreach (var f in unsuffixed)
            {
                var free = Enumerable.Range(0, 5).FirstOrDefault(i => !usedIndexes.Contains(i), -1);
                if (free < 0)
                {
                    state.Warnings.Add($"无法判定 {Path.GetFileName(f)} 的难度（已没有空余难度位），已跳过");
                    continue;
                }
                if (unsuffixed.Count == 1 && usedIndexes.Count == 0) free = 3;
                usedIndexes.Add(free);
                selected.Add((f, free, null, null));
                state.Warnings.Add($"无法从文件名判断 {Path.GetFileName(f)} 的难度，已按 {Catalog.DifficultyNames[free]} 处理，请确认");
            }
        }

        selected = selected.OrderBy(s => s.Index).ToList();
        foreach (var (file, idx, note, constant) in selected)
        {
            var rel = Path.GetRelativePath(stageDir, file).Replace('\\', '/');
            var text = ImportUtil.ReadTextFile(file);
            var info = Ma2Notes.Inspect(text);
            var (notes, source, warns) = Ma2Notes.Resolve(info, Path.GetFileName(file));
            state.Warnings.AddRange(warns);
            if (notes <= 0)
            {
                state.Warnings.Add($"{Path.GetFileName(file)} 未识别到音符，已跳过该难度");
                continue;
            }
            state.Charts.Add(new StagingChart
            {
                SourceFile = rel,
                DifficultyIndex = idx,
                MaidataLevel = null,
                Constant = constant,
                Notes = notes,
                Designer = note?.Designer,
            });
        }
        state.Charts = state.Charts.OrderBy(c => c.DifficultyIndex).ToList();

        state.Title = xml?.Title ?? ImportUtil.TitleFromSourceName(meta.SourceName);
        state.Artist = xml?.Artist ?? "";
        state.Designer = xml?.Designer ?? state.Charts.Select(c => c.Designer).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)) ?? "";
        state.Bpm = xml?.Bpm;
        if (xml is null)
        {
            state.Warnings.Add("包内未找到可用的 Music.xml：曲名/艺术家来自文件名，定数与 BPM 请在下一步填写确认");
        }
        if (string.IsNullOrWhiteSpace(state.Artist)) state.Artist = "";
        if (string.IsNullOrWhiteSpace(state.Designer)) state.Designer = state.Title ?? "";
        return state;
    }

    // =====================================================================
    //  Jacket
    // =====================================================================

    private static string? PickAndStageJacket(string stageDir, string packageDir)
    {
        string[] preferred =
        {
            "bg.png", "bg.jpg", "bg.jpeg", "jacket.png", "jacket.jpg", "jacket.jpeg",
            "cover.png", "cover.jpg", "cover.jpeg", "banner.png", "banner.jpg", "illust.png", "illust.jpg",
        };
        List<string> images;
        try
        {
            images = Directory.EnumerateFiles(packageDir, "*", SearchOption.AllDirectories)
                .Where(p => ImageExts.Contains(Path.GetExtension(p).ToLowerInvariant()))
                .Where(p => !ImportUtil.IsJunkRelativePath(Path.GetRelativePath(packageDir, p)))
                .Where(p => { try { return new FileInfo(p).Length <= 20L * 1024 * 1024; } catch { return false; } })
                .ToList();
        }
        catch
        {
            return null;
        }
        if (images.Count == 0) return null;

        string? chosen = null;
        foreach (var name in preferred)
        {
            chosen = images
                .Where(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
            if (chosen is not null) break;
        }
        if (chosen is null)
            chosen = images.OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(p => p, StringComparer.Ordinal).First();

        byte[] data;
        try { data = File.ReadAllBytes(chosen); }
        catch { return null; }
        var ext = ImportUtil.SniffImageExt(data);
        if (ext is null) return null; // webp/bmp etc. -> default cover
        var target = Path.Combine(stageDir, "jacket." + ext);
        ImportStore.WriteAtomicBytes(target, data);
        return ext;
    }

    public byte[]? GetStagedJacket(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || !TokenRegex.IsMatch(token)) return null;
        var stageDir = Path.Combine(_stagingRoot, token);
        if (!ImportUtil.IsWithin(_stagingRoot, stageDir)) return null;
        var state = ImportStore.TryRead<StagingState>(Path.Combine(stageDir, "state.json"), out _);
        if (state?.JacketExt is null) return null;
        foreach (var ext in ImageExts.Append(".webp"))
        {
            var p = Path.Combine(stageDir, "jacket" + ext);
            if (File.Exists(p)) return File.ReadAllBytes(p);
        }
        return null;
    }

    // =====================================================================
    //  Manifest: list / remove
    // =====================================================================

    private ManifestDoc LoadManifest()
    {
        var doc = ImportStore.TryRead<ManifestDoc>(_manifestPath, out var error);
        if (doc is null)
        {
            if (error is not null)
                throw new ImportException("MANIFEST_CORRUPT", "已导入清单 data/manifest.json 无法解析：" + error, 500);
            return new ManifestDoc();
        }
        doc.Items ??= new Dictionary<string, ManifestItem>();
        return doc;
    }

    private void SaveManifest(ManifestDoc doc)
    {
        ImportStore.WriteAtomic(_manifestPath, ImportStore.Serialize(doc));
    }

    public List<ImportedChartItem> ListCustom()
    {
        lock (_lock)
        {
            var doc = LoadManifest();
            return doc.Items.Values
                .OrderByDescending(x => x.CreatedAt, StringComparer.Ordinal)
                .ThenByDescending(x => x.MusicId)
                .Select(x => new ImportedChartItem
                {
                    MusicId = x.MusicId,
                    Title = x.Title,
                    Artist = x.Artist,
                    Designer = x.Designer,
                    Bpm = x.Bpm,
                    AudioSourceId = x.AudioSourceId,
                    AudioSourceTitle = x.AudioSourceTitle,
                    UsePackageAudio = x.UsePackageAudio,
                    CreatedAt = x.CreatedAt,
                    JacketUrl = JacketService.UrlFor(x.MusicId),
                    Charts = x.Charts.Select(c => new ImportedChartSummary
                    {
                        DifficultyIndex = c.DifficultyIndex,
                        Difficulty = c.Difficulty,
                        Constant = c.Constant,
                        Notes = c.Notes,
                    }).ToList(),
                }).ToList();
        }
    }

    public void RemoveCustom(int musicId)
    {
        lock (_lock)
        {
            var doc = LoadManifest();
            var key = musicId.ToString(CultureInfo.InvariantCulture);
            if (!doc.Items.TryGetValue(key, out var item))
                throw new ImportException("NOT_FOUND", $"未找到已导入的自制谱 #{musicId}", 404);

            try
            {
                var toDelete = new List<string>();
                foreach (var rel in item.Files ?? new List<string>())
                {
                    var full = Path.Combine(_streamingAssets, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (ImportUtil.IsWithin(_customRoot, full) && File.Exists(full)) toDelete.Add(full);
                }
                // Always also clean the canonical paths for this id (even if manifest.files was incomplete).
                var songDir = Path.Combine(_customRoot, "music", $"music{musicId:000000}");
                if (ImportUtil.IsWithin(_customRoot, songDir) && Directory.Exists(songDir)) toDelete.Add(songDir);
                var laDir = Path.Combine(_customRoot, "LocalAssets");
                foreach (var name in new[] { $"{musicId:000000}", $"{musicId % 10000:000000}" })
                {
                    foreach (var ext in ImageExts)
                    {
                        var p = Path.Combine(laDir, name + ext);
                        if (File.Exists(p)) toDelete.Add(p);
                    }
                }
                foreach (var path in toDelete.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                    else if (File.Exists(path)) File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                throw new ImportException("REMOVE_FAILED", $"移除自制谱 #{musicId} 失败（部分文件可能仍存在）：{ex.Message}", 500);
            }

            doc.Items.Remove(key);
            SaveManifest(doc);
        }
    }

    // =====================================================================
    //  Commit
    // =====================================================================

    public ImportCommitResult Commit(string token, ImportCommitOptions options)
    {
        if (string.IsNullOrWhiteSpace(token) || !TokenRegex.IsMatch(token))
            throw new ImportException("BAD_REQUEST", "缺少或无效的 token", 400);
        if (options is null) throw new ImportException("BAD_REQUEST", "缺少 options", 400);
        var stageDir = Path.Combine(_stagingRoot, token);
        var meta = ImportStore.TryRead<StagingMeta>(Path.Combine(stageDir, "meta.json"), out _);
        if (meta is null) throw new ImportException("STAGING_NOT_FOUND", "暂存的谱面包不存在或已过期，请重新上传或读取", 404);
        var state = ImportStore.TryRead<StagingState>(Path.Combine(stageDir, "state.json"), out _);
        if (state is null || state.Charts.Count == 0 || !meta.Prepared)
            throw new ImportException("NOT_ANALYZED", "谱面包尚未解析成功，请先重新读取", 422);
        if (state.CommittedResult is not null) return state.CommittedResult; // idempotent retry

        var warnings = new List<string>();
        // ---- validate text fields
        var title = CleanField(options.Title, 100);
        if (title.Length == 0) throw new ImportException("INVALID_TITLE", "请填写曲名（不能为空）", 422);
        var artist = CleanField(options.Artist, 100);
        var designer = CleanField(options.Designer, 50);
        if (designer.Length == 0) designer = state.Designer ?? title;

        var bpmD = options.Bpm ?? state.Bpm ?? 120.0;
        if (double.IsNaN(bpmD) || double.IsInfinity(bpmD) || bpmD < 20 || bpmD > 1000)
            throw new ImportException("INVALID_BPM", "BPM 必须在 20–1000 之间", 422);
        var bpmInt = (int)Math.Round(bpmD, MidpointRounding.AwayFromZero);
        if (Math.Abs(bpmD - bpmInt) > 0.001)
            warnings.Add($"BPM {bpmD.ToString("0.##", CultureInfo.InvariantCulture)} 已按游戏字段要求四舍五入为 {bpmInt}");

        var genreId = options.GenreId ?? 105;
        if (!ImportAssets.GenreNames.TryGetValue(genreId, out var genreName))
            throw new ImportException("INVALID_GENRE", "不支持的曲目分类", 422);

        // ---- audio source: package audio (transcoded to ACB/AWB) or an existing in-game song
        var usePackageAudio = options.UsePackageAudio;
        Song? src = null;
        var audioSourceId = 0;
        string? audioTitle;
        string? stagedAudioFull = null;
        if (usePackageAudio)
        {
            if (state.AudioFile is null)
                throw new ImportException("AUDIO_FILE_MISSING", "谱面包内没有可用于自动转码的音频文件，请改用游戏内音源", 422);
            var candidateAudio = Path.Combine(stageDir, state.AudioFile.Replace('/', Path.DirectorySeparatorChar));
            if (!ImportUtil.IsWithin(stageDir, candidateAudio) || !File.Exists(candidateAudio))
                throw new ImportException("AUDIO_FILE_MISSING", "暂存的包内音频不存在，请重新解析谱面包", 422);
            if (!File.Exists(_audioConverterPath))
                throw new ImportException("AUDIO_CONVERTER_UNAVAILABLE", "包内音频转码组件不可用（缺少 MaiAudioConvert）", 422);
            if (!File.Exists(_audioTemplatePath))
                throw new ImportException("AUDIO_CONVERTER_UNAVAILABLE", "包内音频转码模板不可用（缺少 nopreview.acb）", 422);
            stagedAudioFull = candidateAudio;
            audioTitle = "包内音频 · " + Path.GetFileName(state.AudioFile);
        }
        else
        {
            if (options.AudioSourceId is null or <= 0)
                throw new ImportException("AUDIO_SOURCE_REQUIRED", "请选择一首游戏内已有曲目作为音源", 422);
            audioSourceId = options.AudioSourceId.Value;
            src = _catalog.GetSong(audioSourceId);
            if (src is null)
                throw new ImportException("AUDIO_SOURCE_NOT_FOUND", $"所选音源曲目 #{audioSourceId} 不在本机日服 1.71 曲库中，请重新选择", 422);
            if (src.CueId <= 0 || !src.AudioAvailable)
                throw new ImportException("AUDIO_UNAVAILABLE", $"所选音源「{src.Title}」在本机没有可用的音频文件，请换一首", 422);
            audioTitle = src.Title;
        }

        // ---- charts
        if (options.Charts is null || options.Charts.Count == 0)
            throw new ImportException("NO_CHARTS", "请至少保留一个难度谱面", 422);
        var selected = new List<SelectedChart>();
        foreach (var opt in options.Charts)
        {
            var sc = state.Charts.FirstOrDefault(c => string.Equals(c.SourceFile, opt.SourceFile, StringComparison.OrdinalIgnoreCase))
                     ?? state.Charts.FirstOrDefault(c => string.Equals(Path.GetFileName(c.SourceFile), Path.GetFileName(opt.SourceFile ?? ""), StringComparison.OrdinalIgnoreCase));
            if (sc is null)
                throw new ImportException("CHART_NOT_FOUND", $"找不到谱面文件 {opt.SourceFile}，请重新解析谱面包", 422);
            if (opt.DifficultyIndex is < 0 or > 4)
                throw new ImportException("INVALID_DIFFICULTY", "难度索引无效（应为 0–4）", 422);
            if (selected.Any(x => x.DifficultyIndex == opt.DifficultyIndex))
                throw new ImportException("DUPLICATE_DIFFICULTY", $"难度 {Catalog.DifficultyNames[opt.DifficultyIndex]} 重复", 422);
            var constant = opt.Constant;
            if (double.IsNaN(constant) || double.IsInfinity(constant) || constant < 1.0 || constant > 15.9)
                throw new ImportException("INVALID_CONSTANT", $"「{Catalog.DifficultyNames[opt.DifficultyIndex]}」的定数必须在 1.0–15.9 之间", 422);
            constant = Math.Round(constant, 1, MidpointRounding.AwayFromZero);
            if (constant > 15.9) constant = 15.9;
            var level = (int)Math.Floor(constant + 1e-9);
            var dec = (int)Math.Round((constant - level) * 10, MidpointRounding.AwayFromZero);
            if (dec >= 10) { level += 1; dec = 0; }
            if (level < 1 || level > 15) throw new ImportException("INVALID_CONSTANT", "定数对应等级超出范围（1.0–15.9）", 422);
            var srcFileFull = Path.Combine(stageDir, sc.SourceFile.Replace('/', Path.DirectorySeparatorChar));
            if (!ImportUtil.IsWithin(stageDir, srcFileFull) || !File.Exists(srcFileFull))
                throw new ImportException("CHART_NOT_FOUND", $"暂存的谱面文件不存在：{sc.SourceFile}，请重新解析", 422);
            var chartDesigner = CleanField(opt.Designer, 50);
            if (chartDesigner.Length == 0) chartDesigner = designer;
            selected.Add(new SelectedChart
            {
                DifficultyIndex = opt.DifficultyIndex,
                Constant = constant,
                Level = level,
                LevelDecimal = dec,
                MusicLevelId = _catalog.MusicLevelId(level, dec),
                Notes = sc.Notes,
                SourcePath = srcFileFull,
                Designer = chartDesigner,
            });
        }
        selected = selected.OrderBy(c => c.DifficultyIndex).ToList();

        // ---- allocate id + install (all under _lock so two concurrent commits cannot collide)
        lock (_lock)
        {
            // Re-check after waiting for lock: another request may have committed this staging token.
            var refreshed = ImportStore.TryRead<StagingState>(Path.Combine(stageDir, "state.json"), out _);
            if (refreshed?.CommittedResult is not null) return refreshed.CommittedResult;

            var manifest = LoadManifest();
            var existing = ExistingIds(manifest);
            var officialAliases = new HashSet<int>(_catalog.Songs.Values.Select(s => s.Id % 10000));
            // Package-audio imports write A002\SoundData\music{alias}.acb/.awb, so the alias must not
            // shadow any existing SoundData file from any Axxx data directory.
            var audioAliases = usePackageAudio ? OfficialAudioAliases() : new HashSet<int>();
            var localAssetDirs = LocalAssetDirsForCollisionCheck();
            var skipped = new List<int>();

            int? musicId = null;
            for (var cand = 200001; cand <= 999999; cand++)
            {
                if (existing.Contains(cand)) continue;
                if (manifest.Items.ContainsKey(cand.ToString(CultureInfo.InvariantCulture))) continue;
                var alias = cand % 10000;
                if (alias == 0) continue;
                if (officialAliases.Contains(alias)) { if (skipped.Count < 5) skipped.Add(cand); continue; }
                if (usePackageAudio && audioAliases.Contains(alias)) { if (skipped.Count < 5) skipped.Add(cand); continue; }
                if (AliasHasOfficialJacket(alias)) { if (skipped.Count < 5) skipped.Add(cand); continue; }
                if (LocalAssetAliasExists(localAssetDirs, alias)) { if (skipped.Count < 5) skipped.Add(cand); continue; }
                if (Directory.Exists(Path.Combine(_customRoot, "music", $"music{cand:000000}"))) continue;
                musicId = cand;
                break;
            }
            if (musicId is null)
                throw new ImportException("NO_FREE_ID", "没有可用的自制曲目 ID（200001–999999 已用尽或全部冲突）", 500);
            var id = musicId.Value;
            var aliasId = id % 10000;
            var cueId = usePackageAudio ? aliasId : src!.CueId;
            var cueName = usePackageAudio ? title : src!.CueName;
            if (skipped.Count > 0)
                warnings.Add("跳过了封面别名与现有曲目冲突的 ID：" + string.Join(", ", skipped) + "（避免覆盖官曲封面）");

            var songDir = Path.Combine(_customRoot, "music", $"music{id:000000}");
            var laDir = Path.Combine(_customRoot, "LocalAssets");
            // Keep the uploaded jacket's real format (png or jpg); only fall back to png for the default cover.
            var stagedJacketPath = state.JacketExt is null ? null : Path.Combine(stageDir, "jacket." + state.JacketExt);
            var hasStagedJacket = stagedJacketPath is not null && File.Exists(stagedJacketPath);
            var jacketExt = hasStagedJacket ? (state.JacketExt ?? "png") : "png";
            if (jacketExt is not ("png" or "jpg" or "jpeg")) jacketExt = "png";
            var jacketFull = Path.Combine(laDir, $"{id:000000}.{jacketExt}");
            var jacketAliasFull = Path.Combine(laDir, $"{aliasId:000000}.{jacketExt}");
            // Double-check we never overwrite anything in LocalAssets (any extension).
            foreach (var baseName in new[] { $"{id:000000}", $"{aliasId:000000}" })
            {
                foreach (var ext in ImageExts)
                {
                    var p = Path.Combine(laDir, baseName + ext);
                    if (File.Exists(p))
                        throw new ImportException("IMPORT_FAILED", $"封面目标文件已存在，已中止以避免覆盖：{Path.GetFileName(p)}", 500);
                }
            }

            var createdFiles = new List<string>(); // absolute paths
            var createdDirs = new List<string>();
            var tempSongDir = Path.Combine(_customRoot, "music", $".tmp-{id:000000}-{NewToken()[..8]}");
            try
            {
                byte[]? acbBytes = null, awbBytes = null;
                if (usePackageAudio)
                {
                    var outAcb = Path.Combine(stageDir, "work", $"audioconv-{id:000000}.acb");
                    var outAwb = Path.ChangeExtension(outAcb, ".awb");
                    try { if (File.Exists(outAcb)) File.Delete(outAcb); if (File.Exists(outAwb)) File.Delete(outAwb); } catch { }
                    var pad = (-state.First).ToString("0.####", CultureInfo.InvariantCulture);
                    var (aexit, aout, aerr) = RunProcess(_audioConverterPath,
                        new[] { stagedAudioFull!, outAcb, _audioTemplatePath, pad },
                        Path.Combine(stageDir, "work"), 240000);
                    if (aexit != 0)
                        throw new ImportException("AUDIO_CONVERT_FAILED", $"包内音频转码失败（退出码 {aexit}）：{Tail(aerr + "\n" + aout, 700)}", 422);
                    if (!File.Exists(outAcb) || !File.Exists(outAwb))
                        throw new ImportException("AUDIO_CONVERT_FAILED", "包内音频转码未生成 ACB/AWB 文件", 422);
                    acbBytes = File.ReadAllBytes(outAcb);
                    awbBytes = File.ReadAllBytes(outAwb);
                    try { File.Delete(outAcb); File.Delete(outAwb); } catch { }
                }
                Directory.CreateDirectory(tempSongDir);
                createdDirs.Add(tempSongDir);

                // ---- chart files + Music.xml
                var xmlCharts = new List<ImportMusicXmlChart>();
                foreach (var c in selected)
                {
                    var bytes = File.ReadAllBytes(c.SourcePath);
                    var text = ImportUtil.ReadTextFile(c.SourcePath);
                    var info = Ma2Notes.Inspect(text);
                    var notes = c.Notes > 0 ? c.Notes : Ma2Notes.Resolve(info, Path.GetFileName(c.SourcePath)).Notes;
                    if (notes <= 0) throw new ImportException("IMPORT_ERROR", $"谱面 {Path.GetFileName(c.SourcePath)} 没有音符", 422);
                    bytes = Ma2Notes.AppendTrailerIfMissing(bytes, info, notes);
                    var fileName = $"{id:000000}_{c.DifficultyIndex:00}.ma2";
                    var target = Path.Combine(tempSongDir, fileName);
                    File.WriteAllBytes(target, bytes);
                    c.Notes = notes;
                    xmlCharts.Add(new ImportMusicXmlChart
                    {
                        DifficultyIndex = c.DifficultyIndex,
                        Level = c.Level,
                        LevelDecimal = c.LevelDecimal,
                        MusicLevelId = c.MusicLevelId,
                        MaxNotes = notes,
                        NotesType = 0,
                        Designer = c.Designer,
                    });
                }

                var xml = ImportMusicXmlBuilder.Build(new ImportMusicXmlInput
                {
                    MusicId = id,
                    Title = title,
                    Artist = artist,
                    SortName = title,
                    Bpm = bpmInt,
                    GenreId = genreId,
                    GenreName = genreName,
                    CueId = cueId,
                    CueName = cueName,
                    Charts = xmlCharts,
                });
                var xmlTarget = Path.Combine(tempSongDir, "Music.xml");
                File.WriteAllText(xmlTarget, xml, new UTF8Encoding(false));

                // ---- move song dir into place
                Directory.CreateDirectory(Path.GetDirectoryName(songDir)!);
                Directory.Move(tempSongDir, songDir);
                createdDirs.Remove(tempSongDir);
                createdDirs.Add(songDir);

                // ---- jacket (full id + game's mod-10000 alias)
                Directory.CreateDirectory(laDir);
                byte[] jacketBytes;
                if (hasStagedJacket)
                {
                    jacketBytes = File.ReadAllBytes(stagedJacketPath!);
                }
                else
                {
                    if (_defaultCoverBytes is not null)
                    {
                        jacketBytes = _defaultCoverBytes;
                    }
                    else
                    {
                        var def = Path.Combine(_assetsDir, "default_cover.png");
                        jacketBytes = File.Exists(def) ? File.ReadAllBytes(def) : ImportAssets.FallbackCoverPng();
                    }
                }
                if (jacketBytes.Length == 0) jacketBytes = ImportAssets.FallbackCoverPng();
                ImportStore.WriteAtomicBytes(jacketFull, jacketBytes);
                createdFiles.Add(jacketFull);
                ImportStore.WriteAtomicBytes(jacketAliasFull, jacketBytes);
                createdFiles.Add(jacketAliasFull);

                // ---- package audio converted to ACB/AWB (cueName.id == alias; files live in A002\SoundData)
                if (usePackageAudio)
                {
                    var sdDir = Path.Combine(_customRoot, "SoundData");
                    Directory.CreateDirectory(sdDir);
                    var acbTarget = Path.Combine(sdDir, $"music{aliasId:000000}.acb");
                    var awbTarget = Path.Combine(sdDir, $"music{aliasId:000000}.awb");
                    if (File.Exists(acbTarget) || File.Exists(awbTarget))
                        throw new ImportException("AUDIO_TARGET_EXISTS", "目标音频文件已存在，已中止以避免覆盖（可能与另一首自制曲别名冲突）", 500);
                    ImportStore.WriteAtomicBytes(acbTarget, acbBytes!);
                    createdFiles.Add(acbTarget);
                    ImportStore.WriteAtomicBytes(awbTarget, awbBytes!);
                    createdFiles.Add(awbTarget);
                }

                // ---- manifest (last; rollback everything if this fails)
                var createdAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                var relFiles = new List<string>
                {
                    $"A002\\music\\music{id:000000}\\Music.xml",
                };
                foreach (var c in selected) relFiles.Add($"A002\\music\\music{id:000000}\\{id:000000}_{c.DifficultyIndex:00}.ma2");
                relFiles.Add($"A002\\LocalAssets\\{id:000000}.{jacketExt}");
                relFiles.Add($"A002\\LocalAssets\\{aliasId:000000}.{jacketExt}");
                if (usePackageAudio)
                {
                    relFiles.Add($"A002\\SoundData\\music{aliasId:000000}.acb");
                    relFiles.Add($"A002\\SoundData\\music{aliasId:000000}.awb");
                }

                var item = new ManifestItem
                {
                    MusicId = id,
                    Title = title,
                    Artist = artist,
                    Designer = designer,
                    Bpm = bpmInt,
                    GenreId = genreId,
                    AudioSourceId = usePackageAudio ? 0 : audioSourceId,
                    AudioSourceTitle = audioTitle,
                    UsePackageAudio = usePackageAudio,
                    AudioFile = state.AudioFile,
                    CueId = cueId,
                    CreatedAt = createdAt,
                    InstalledPath = $"A002\\music\\music{id:000000}",
                    Files = relFiles,
                    JacketFile = $"A002\\LocalAssets\\{id:000000}.{jacketExt}",
                    JacketAlias = $"A002\\LocalAssets\\{aliasId:000000}.{jacketExt}",
                    Charts = selected.Select(c => new ImportedChartSummary
                    {
                        DifficultyIndex = c.DifficultyIndex,
                        Difficulty = Catalog.DifficultyNames[c.DifficultyIndex],
                        Constant = c.Constant,
                        Notes = c.Notes,
                    }).ToList(),
                    SourceName = state.SourceName,
                    Warnings = warnings.ToList(),
                };
                manifest.Items[id.ToString(CultureInfo.InvariantCulture)] = item;
                SaveManifest(manifest);

                var result = new ImportCommitResult
                {
                    MusicId = id,
                    Title = title,
                    Charts = item.Charts.Select(c => new ImportedChartSummary
                    {
                        DifficultyIndex = c.DifficultyIndex,
                        Difficulty = c.Difficulty,
                        Constant = c.Constant,
                        Notes = c.Notes,
                    }).ToList(),
                    AudioSourceId = usePackageAudio ? 0 : audioSourceId,
                    AudioSourceTitle = audioTitle,
                    UsePackageAudio = usePackageAudio,
                    InstalledPath = item.InstalledPath,
                    Warnings = warnings.ToList(),
                };

                // Persist the idempotency marker only after everything succeeded.
                state.CommittedResult = result;
                state.Warnings = state.Warnings.Concat(warnings).Distinct().ToList();
                try { ImportStore.WriteAtomic(Path.Combine(stageDir, "state.json"), ImportStore.Serialize(state)); } catch { /* non fatal */ }
                return result;
            }
            catch (Exception ex)
            {
                // ---- rollback: remove this song's files/dir, leave official data and other customs untouched
                try
                {
                    foreach (var f in createdFiles)
                    {
                        if (ImportUtil.IsWithin(_customRoot, f) && File.Exists(f)) File.Delete(f);
                    }
                    foreach (var d in createdDirs.AsEnumerable().Reverse())
                    {
                        if (ImportUtil.IsWithin(_customRoot, d) && Directory.Exists(d)) Directory.Delete(d, recursive: true);
                    }
                    // manifest: remove the entry we might have added (only our own id)
                    try
                    {
                        var m2 = LoadManifest();
                        var k = id.ToString(CultureInfo.InvariantCulture);
                        if (m2.Items.ContainsKey(k) && m2.Items[k].CreatedAt == (m2.Items[k].CreatedAt) && m2.Items[k].MusicId == id)
                        {
                            // Remove only if this commit wrote it (manifest save happens once, so if it exists, it is ours here)
                            m2.Items.Remove(k);
                            SaveManifest(m2);
                        }
                    }
                    catch { /* best effort */ }
                }
                catch (Exception rollbackEx)
                {
                    Console.Error.WriteLine($"[MaiDeck] 回滚自制谱导入失败：{rollbackEx}");
                }
                if (ex is ImportException) throw;
                throw new ImportException("IMPORT_FAILED", "写入自制谱失败（已回滚）：" + ex.Message, 500);
            }
        }
    }

    private sealed class SelectedChart
    {
        public int DifficultyIndex { get; set; }
        public double Constant { get; set; }
        public int Level { get; set; }
        public int LevelDecimal { get; set; }
        public int MusicLevelId { get; set; }
        public int Notes { get; set; }
        public string SourcePath { get; set; } = "";
        public string Designer { get; set; } = "";
    }

    private static string CleanField(string? raw, int max)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim())
        {
            if (char.IsControl(ch) || ch == '\r' || ch == '\n' || ch == '\t') sb.Append(' ');
            else sb.Append(ch);
        }
        var s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        if (s.Length > max) s = s[..max].TrimEnd();
        return s;
    }

    // ---------------------------------------------------------------- id helpers

    private IEnumerable<string> EnumerateDataDirs()
    {
        try
        {
            return Directory.EnumerateDirectories(_streamingAssets)
                .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^[A-Za-z]\d{3}$"))
                .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal);
        }
        catch
        {
            return Enumerable.Empty<string>();
        }
    }

    private HashSet<int> ExistingIds(ManifestDoc manifest)
    {
        var set = new HashSet<int>(_catalog.Songs.Keys);
        foreach (var saDir in EnumerateDataDirs())
        {
            var musicRoot = Path.Combine(saDir, "music");
            if (!Directory.Exists(musicRoot)) continue;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(musicRoot))
                {
                    var m = MusicDirRegex.Match(Path.GetFileName(d));
                    if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0)
                        set.Add(id);
                }
            }
            catch { /* ignore */ }
        }
        foreach (var key in manifest.Items.Keys)
            if (int.TryParse(key, out var id)) set.Add(id);
        return set;
    }

    private bool AliasHasOfficialJacket(int alias)
    {
        var aliasKey = $"{alias:000000}";
        foreach (var saDir in EnumerateDataDirs())
        {
            if (File.Exists(Path.Combine(saDir, "AssetBundleImages", "jacket", $"ui_jacket_{aliasKey}.ab"))) return true;
            if (Directory.Exists(Path.Combine(saDir, "LocalAssets")))
            {
                foreach (var ext in ImageExts)
                    if (File.Exists(Path.Combine(saDir, "LocalAssets", aliasKey + ext))) return true;
            }
        }
        return false;
    }

    private List<string> LocalAssetDirsForCollisionCheck()
    {
        var dirs = new List<string>();
        foreach (var saDir in EnumerateDataDirs())
        {
            var la = Path.Combine(saDir, "LocalAssets");
            if (Directory.Exists(la)) dirs.Add(la);
        }
        var pkg = Directory.GetParent(_streamingAssets)?.Parent?.FullName;
        if (!string.IsNullOrEmpty(pkg))
        {
            var rootLa = Path.Combine(pkg, "LocalAssets");
            if (Directory.Exists(rootLa)) dirs.Add(rootLa);
        }
        return dirs;
    }

    private static bool LocalAssetAliasExists(List<string> dirs, int alias)
    {
        var aliasKey = $"{alias:000000}";
        foreach (var d in dirs)
            foreach (var ext in ImageExts)
                if (File.Exists(Path.Combine(d, aliasKey + ext))) return true;
        return false;
    }

    private static void SafeDeleteDir(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}
