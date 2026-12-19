using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>Staging bookkeeping written by Upload / Analyze (internal, not part of the wire contract).</summary>
internal sealed class StagingMeta
{
    public string Token { get; set; } = "";
    public string SourceName { get; set; } = "";
    /// <summary>zip | txt | ma2 | dir</summary>
    public string Kind { get; set; } = "zip";
    public string UploadedAt { get; set; } = "";
    public long Size { get; set; }
    public bool Prepared { get; set; }
    /// <summary>For local-directory snapshots: audio files are detected but not copied; remember that fact.</summary>
    public bool HasAudioHint { get; set; }
}

internal sealed class StagingChart
{
    public string SourceFile { get; set; } = "";
    public int DifficultyIndex { get; set; }
    public int? MaidataLevel { get; set; }
    public double? Constant { get; set; }
    public int Notes { get; set; }
    /// <summary>Per-chart designer parsed from the package (&amp;des_N or Music.xml notesDesigner.str).</summary>
    public string? Designer { get; set; }
}

/// <summary>Internal analysis snapshot persisted to staging/&lt;token&gt;/state.json.</summary>
internal sealed class StagingState
{
    public string Token { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string SourceType { get; set; } = "ma2";
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Designer { get; set; }
    public double? Bpm { get; set; }
    public bool HasAudio { get; set; }
    /// <summary>"package/track.mp3" (relative to staging dir) when a convertible audio file was staged.</summary>
    public string? AudioFile { get; set; }
    /// <summary>Simai &amp;first offset (seconds) to crop from the package audio when converting.</summary>
    public double First { get; set; }
    /// <summary>jpg | png | jpeg when staging/&lt;token&gt;/jacket.&lt;ext&gt; exists.</summary>
    public string? JacketExt { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<StagingChart> Charts { get; set; } = new();
    public ImportCommitResult? CommittedResult { get; set; }
}

/// <summary>One installed custom song, as persisted in data/manifest.json.</summary>
internal sealed class ManifestItem
{
    public int MusicId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Designer { get; set; } = "";
    public double Bpm { get; set; }
    public int GenreId { get; set; }
    public int AudioSourceId { get; set; }
    public string? AudioSourceTitle { get; set; }
    public bool UsePackageAudio { get; set; }
    public string? AudioFile { get; set; }
    public int CueId { get; set; }
    public string CreatedAt { get; set; } = "";
    public string InstalledPath { get; set; } = "";
    /// <summary>Paths relative to StreamingAssets (A002\…), in the order they were created.</summary>
    public List<string> Files { get; set; } = new();
    public string? JacketFile { get; set; }
    public string? JacketAlias { get; set; }
    public List<ImportedChartSummary> Charts { get; set; } = new();
    public string? SourceName { get; set; }
    public List<string> Warnings { get; set; } = new();
}

internal sealed class ManifestDoc
{
    public int Version { get; set; } = 1;
    public Dictionary<string, ManifestItem> Items { get; set; } = new();
}

/// <summary>JSON + atomic-write helpers for the importer's own small state files.</summary>
internal static class ImportStore
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static readonly JsonSerializerOptions CompactJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOpts);

    public static T? TryRead<T>(string path, out string? error) where T : class
    {
        error = null;
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text)) return null;
            var obj = JsonSerializer.Deserialize<T>(text, JsonOpts);
            if (obj is null) error = "内容为空";
            return obj;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Write a file atomically: temp file in the same directory, then File.Move(overwrite).</summary>
    public static void WriteAtomic(string path, string content, Encoding? encoding = null)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            File.WriteAllText(tmp, content, encoding ?? new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
        }
    }

    public static void WriteAtomicBytes(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
        }
    }
}
