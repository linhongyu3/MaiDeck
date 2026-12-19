using System.Text.Json.Serialization;

namespace MaiDeck.Models;

/// <summary>
/// Domain error raised by the self-made chart import pipeline.
/// <para><see cref="Code"/> / <see cref="HttpStatus"/> / <see cref="Exception.Message"/> are read by
/// Program.cs' global error mapper (via reflection) and rendered as
/// <c>{"ok":false,"error":{"code":"…","message":"…"}}</c>.</para>
/// </summary>
public sealed class ImportException : Exception
{
    /// <summary>Contract error code, e.g. IMPORT_ERROR / BAD_REQUEST / NOT_FOUND.</summary>
    public string Code { get; }

    /// <summary>HTTP status suggested for this error (400 / 404 / 413 / 422 / 500).</summary>
    public int HttpStatus { get; }

    public ImportException(string code, string message, int httpStatus = 422) : base(message)
    {
        Code = code;
        HttpStatus = httpStatus;
    }
}

/// <summary>Result of <c>ChartImportService.ConverterInfo()</c> (also surfaced in GET /api/status).</summary>
public sealed class ImportConverterInfo
{
    [JsonPropertyName("available")] public bool Available { get; set; }

    /// <summary>MuConvert version without build metadata, e.g. "0.4.2". Null when unavailable.</summary>
    [JsonPropertyName("version")] public string? Version { get; set; }

    /// <summary>Absolute path of the converter executable that was probed.</summary>
    [JsonPropertyName("path")] public string? Path { get; set; }

    /// <summary>Human readable reason when <see cref="Available"/> is false.</summary>
    [JsonPropertyName("error")] public string? Error { get; set; }

    [JsonPropertyName("license")] public string? License { get; set; } = "LGPL-3.0";
}

/// <summary>Payload returned by <c>POST /api/import/analyze</c> (contract §4).</summary>
public sealed class ImportAnalysis
{
    [JsonPropertyName("token")] public string Token { get; set; } = "";

    /// <summary>"simai" or "ma2".</summary>
    [JsonPropertyName("sourceType")] public string SourceType { get; set; } = "ma2";

    [JsonPropertyName("sourceName")] public string SourceName { get; set; } = "";

    [JsonPropertyName("title")] public string? Title { get; set; }

    [JsonPropertyName("artist")] public string? Artist { get; set; }

    [JsonPropertyName("designer")] public string? Designer { get; set; }

    [JsonPropertyName("bpm")] public double? Bpm { get; set; }

    [JsonPropertyName("charts")] public List<ImportAnalysisChart> Charts { get; set; } = new();

    /// <summary>"…/api/import/staging/{token}/jacket" when a cover was detected, otherwise null.</summary>
    [JsonPropertyName("jacketUrl")] public string? JacketUrl { get; set; }

    /// <summary>True when the package ships an audio file that MaiDeck can convert to game ACB/AWB.</summary>
    [JsonPropertyName("hasAudio")] public bool HasAudio { get; set; }

    /// <summary>File name of the audio track that will be converted, e.g. "track.mp3".</summary>
    [JsonPropertyName("audioFile")] public string? AudioFile { get; set; }

    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new();

    [JsonPropertyName("errors")] public List<string> Errors { get; set; } = new();
}

/// <summary>One detected difficulty in an analysis result.</summary>
public sealed class ImportAnalysisChart
{
    /// <summary>0 BASIC, 1 ADVANCED, 2 EXPERT, 3 MASTER, 4 Re:MASTER.</summary>
    [JsonPropertyName("difficultyIndex")] public int DifficultyIndex { get; set; }

    [JsonPropertyName("difficulty")] public string Difficulty { get; set; } = "";

    /// <summary>Simai <c>&amp;inote_N</c> number; null for MA2 packages (no maidata).</summary>
    [JsonPropertyName("maidataLevel")] public int? MaidataLevel { get; set; }

    [JsonPropertyName("notes")] public int Notes { get; set; }

    /// <summary>Chart constant parsed from &amp;lv_N / Music.xml (level.levelDecimal); null when unknown.</summary>
    [JsonPropertyName("constant")] public double? Constant { get; set; }

    /// <summary>Staged file name (relative to the staging work root) echoed back in commit options.</summary>
    [JsonPropertyName("sourceFile")] public string SourceFile { get; set; } = "";

    [JsonPropertyName("included")] public bool Included { get; set; } = true;
}

/// <summary>Body of <c>POST /api/import/commit</c>.</summary>
public sealed class ImportCommitRequest
{
    [JsonPropertyName("token")] public string? Token { get; set; }

    [JsonPropertyName("options")] public ImportCommitOptions? Options { get; set; }
}

/// <summary>User-editable fields submitted with a commit.</summary>
public sealed class ImportCommitOptions
{
    [JsonPropertyName("title")] public string? Title { get; set; }

    [JsonPropertyName("artist")] public string? Artist { get; set; }

    [JsonPropertyName("designer")] public string? Designer { get; set; }

    [JsonPropertyName("bpm")] public double? Bpm { get; set; }

    [JsonPropertyName("genreId")] public int? GenreId { get; set; }

    /// <summary>Music ID of an existing official song whose audio is reused (not the cue id).</summary>
    [JsonPropertyName("audioSourceId")] public int? AudioSourceId { get; set; }

    /// <summary>When true, convert the audio shipped in the package to ACB/AWB and use it (ignores AudioSourceId).</summary>
    [JsonPropertyName("usePackageAudio")] public bool UsePackageAudio { get; set; }

    [JsonPropertyName("charts")] public List<ImportChartOption>? Charts { get; set; }
}

/// <summary>One chart selection in commit options; <see cref="SourceFile"/> is echoed from analysis.</summary>
public sealed class ImportChartOption
{
    [JsonPropertyName("sourceFile")] public string? SourceFile { get; set; }

    [JsonPropertyName("difficultyIndex")] public int DifficultyIndex { get; set; }

    [JsonPropertyName("constant")] public double Constant { get; set; }

    [JsonPropertyName("designer")] public string? Designer { get; set; }
}

/// <summary>Result of a successful commit (contract §4).</summary>
public sealed class ImportCommitResult
{
    [JsonPropertyName("musicId")] public int MusicId { get; set; }

    [JsonPropertyName("title")] public string Title { get; set; } = "";

    [JsonPropertyName("charts")] public List<ImportedChartSummary> Charts { get; set; } = new();

    [JsonPropertyName("audioSourceId")] public int AudioSourceId { get; set; }

    [JsonPropertyName("audioSourceTitle")] public string? AudioSourceTitle { get; set; }

    /// <summary>True when the song uses audio converted from the package (stored in A002\SoundData).</summary>
    [JsonPropertyName("usePackageAudio")] public bool UsePackageAudio { get; set; }

    /// <summary>Relative to StreamingAssets, e.g. "A002\music\music200001".</summary>
    [JsonPropertyName("installedPath")] public string InstalledPath { get; set; } = "";

    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new();
}

/// <summary>Compact chart info used by commit results and by GET /api/import/custom items.</summary>
public sealed class ImportedChartSummary
{
    [JsonPropertyName("difficultyIndex")] public int DifficultyIndex { get; set; }

    [JsonPropertyName("difficulty")] public string Difficulty { get; set; } = "";

    [JsonPropertyName("constant")] public double Constant { get; set; }

    [JsonPropertyName("notes")] public int Notes { get; set; }
}

/// <summary>One installed custom song shown by <c>GET /api/import/custom</c>.</summary>
public sealed class ImportedChartItem
{
    [JsonPropertyName("musicId")] public int MusicId { get; set; }

    [JsonPropertyName("title")] public string Title { get; set; } = "";

    [JsonPropertyName("artist")] public string Artist { get; set; } = "";

    [JsonPropertyName("designer")] public string Designer { get; set; } = "";

    [JsonPropertyName("bpm")] public double Bpm { get; set; }

    [JsonPropertyName("audioSourceId")] public int AudioSourceId { get; set; }

    [JsonPropertyName("audioSourceTitle")] public string? AudioSourceTitle { get; set; }

    [JsonPropertyName("usePackageAudio")] public bool UsePackageAudio { get; set; }

    [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";

    [JsonPropertyName("jacketUrl")] public string? JacketUrl { get; set; }

    [JsonPropertyName("charts")] public List<ImportedChartSummary> Charts { get; set; } = new();
}

/// <summary>
/// Helper result of inspecting a single MA2 chart file (note count + notes about the count).
/// Not part of the wire contract; used internally and by tests.
/// </summary>
public sealed class ImportChartResult
{
    public int DifficultyIndex { get; set; }

    public string Difficulty { get; set; } = "";

    public int Notes { get; set; }

    /// <summary>"T_NUM_ALL" when the file carried a stats trailer, "counted" when computed line by line.</summary>
    public string NotesSource { get; set; } = "";

    public bool HasStatsTrailer { get; set; }

    public List<string> Warnings { get; set; } = new();
}
