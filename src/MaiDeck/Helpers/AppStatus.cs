namespace MaiDeck.Helpers;

/// <summary>Snapshot of the app/game/account state used by the native views.</summary>
public sealed class AppStatus
{
    public bool Detected { get; set; }
    public string? PackageDir { get; set; }
    public string? StreamingAssets { get; set; }
    public string? GameError { get; set; }
    public int MusicCount { get; set; }
    public string LatestVersionName { get; set; } = "";
    public int LatestVersionCount { get; set; }
    public int CustomCount { get; set; }
    public bool CustomDirExists { get; set; }
    public bool IsCustomPath { get; set; }
    public string? AppliedFrom { get; set; }
    public bool ConverterAvailable { get; set; }
    public string? ConverterVersion { get; set; }
    public string DataDir { get; set; } = "";
    public string AccountDir { get; set; } = "";
    public bool LoggedIn { get; set; }
    public string? UserName { get; set; }
    public string? Email { get; set; }
    public bool Remember { get; set; }
    public string ApiBase { get; set; } = "";
    public string WebBase { get; set; } = "";
}
