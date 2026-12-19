using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaiDeck.Services;

/// <summary>
/// Filesystem layout + discovery of the game's StreamingAssets folder.
///
/// Portable ("移动版") layout:
///   * The program folder (AppRoot) may be moved anywhere. It contains assets/ and vendor/
///     next to MaiDeck.exe. If launched from source (bin/Debug/...), AppRoot is found by
///     walking up to the folder that has assets/.
///   * ALL program data lives inside the program folder: AppRoot\data\
///     (config.json, manifest.json, staging/, logs/). Nothing is written to C:\ root or temp.
///   * Only ACCOUNT data (the saved Aqua Net login token, session.json) is kept outside the
///     program folder, in %APPDATA%\MaiDeck (C:\Users\&lt;user&gt;\AppData\Roaming\MaiDeck).
///   * The game path is resolved from: env var -> config.json (custom path, set from the
///     Settings page) -> auto-detection around AppRoot/workspace.
/// </>
/// Nothing here writes to the game folder.
public sealed class GamePaths
{
    public const string CustomDataDir = "A002";

    public string AppRoot { get; private set; } = "";
    public string WebRoot => Path.Combine(AppRoot, "web");
    public string AssetsDir => Path.Combine(AppRoot, "assets");
    /// <summary>Program data directory: AppRoot\data (or MAIDECK_DATA_DIR for tests/development).</summary>
    public string DataDir { get; private set; } = "";
    /// <summary>Account-only directory: %APPDATA%\MaiDeck. Only session.json is stored here.</summary>
    public string AccountDir { get; private set; } = "";
    public string StagingDir => Path.Combine(DataDir, "staging");
    public string ManifestPath => Path.Combine(DataDir, "manifest.json");
    public string SessionPath => Path.Combine(AccountDir, "session.json");
    public string ConfigPath => Path.Combine(DataDir, "config.json");
    public string JacketCacheDir => Path.Combine(AssetsDir, "jackets");
    /// <summary>Single-file cover archive (much friendlier to exFAT's large clusters than 1500+ tiny files).</summary>
    public string JacketArchivePath => Path.Combine(AssetsDir, "jackets.zip");
    public string DefaultCover => Path.Combine(AssetsDir, "default_cover.png");
    public string ConverterPath => Path.Combine(AppRoot, "vendor", "MuConvert", "MuConvert.exe");
    public string? StreamingAssets { get; private set; }
    public string? PackageDir { get; private set; }
    public string? GameError { get; private set; }
    /// <summary>How the current game path was chosen: "env" | "config" | "auto" | null.</summary>
    public string? AppliedFrom { get; private set; }
    public bool IsCustomPath => AppliedFrom == "config";
    public string? ConfigError { get; private set; }

    private GamePaths() { }

    /// <summary>Default account directory: %APPDATA%\MaiDeck (Roaming). Only session.json is kept here.</summary>
    public static string DefaultDataDir()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = Environment.GetEnvironmentVariable("APPDATA") ?? "";
        if (string.IsNullOrWhiteSpace(appData))
            appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Roaming");
        return Path.Combine(appData, "MaiDeck");
    }

    /// <summary>Default program data directory (inside the app folder): &lt;AppRoot&gt;\data.</summary>
    public static string DefaultProgramDataDir(string? appRoot = null)
    {
        var envData = Environment.GetEnvironmentVariable("MAIDECK_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envData)) return Path.GetFullPath(envData);
        return Path.Combine(appRoot ?? AppContext.BaseDirectory, "data");
    }

    public static GamePaths Discover()
    {
        var gp = new GamePaths();
        gp.AppRoot = FindAppRoot();
        var envData = Environment.GetEnvironmentVariable("MAIDECK_DATA_DIR");
        gp.DataDir = !string.IsNullOrWhiteSpace(envData) ? Path.GetFullPath(envData) : Path.Combine(gp.AppRoot, "data");
        var envAccount = Environment.GetEnvironmentVariable("MAIDECK_ACCOUNT_DIR");
        gp.AccountDir = !string.IsNullOrWhiteSpace(envAccount)
            ? Path.GetFullPath(envAccount)
            : !string.IsNullOrWhiteSpace(envData) ? Path.GetFullPath(envData) : DefaultDataDir();
        try
        {
            Directory.CreateDirectory(gp.DataDir);
            Directory.CreateDirectory(gp.StagingDir);
        }
        catch
        {
            // discovery may still work read-only; writes will report errors later
        }
        gp.ResolveGame();
        return gp;
    }

    private static string FindAppRoot()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dir = new DirectoryInfo(baseDir);
        // Portable/desktop app folder: exe next to assets/ (+ vendor/)  -> AppRoot is the exe folder itself.
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "assets", "default_cover.png")) || Directory.Exists(Path.Combine(dir.FullName, "assets", "jackets")))
                return dir.FullName;
            // Development/tests: the runnable app folder is <solution>\app (AppRoot = ...\app).
            var appDir = Path.Combine(dir.FullName, "app");
            if (File.Exists(Path.Combine(appDir, "assets", "default_cover.png")) || Directory.Exists(Path.Combine(appDir, "assets", "jackets")))
                return appDir;
        }
        return baseDir;
    }

    private static bool IsStreamingAssets(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return false;
            if (Directory.Exists(Path.Combine(path, "A000", "music"))) return true;
            foreach (var d in Directory.EnumerateDirectories(path, "A???"))
            {
                if (Directory.Exists(Path.Combine(d, "music"))) return true;
            }
        }
        catch
        {
            // ignore
        }
        return false;
    }

    /// <summary>
    /// Accepts the many shapes of "game path" a user may type/paste/select and turns it into
    /// the canonical StreamingAssets directory.  Returns false with a friendly Chinese message
    /// when nothing usable is found there.
    /// </summary>
    public static bool TryResolveGamePathInput(string? raw, out string streamingAssets, out string error)
    {
        streamingAssets = "";
        error = "";
        var text = (raw ?? "").Trim().Trim('"').Trim();
        if (text.Length == 0)
        {
            error = "请输入游戏路径。";
            return false;
        }
        string full;
        try
        {
            full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(text));
        }
        catch (Exception ex)
        {
            error = "路径格式无效：" + ex.Message;
            return false;
        }

        var candidates = new List<string>();
        void AddDir(string? p)
        {
            if (!string.IsNullOrWhiteSpace(p)) candidates.Add(p!);
        }

        if (File.Exists(full))
        {
            // e.g. ...\Package\Sinmai.exe or a file inside the Package folder
            var dir = Path.GetDirectoryName(full);
            AddDir(Combine(dir, "Sinmai_Data", "StreamingAssets"));
            AddDir(Combine(dir, "StreamingAssets"));
            if (dir is not null && Path.GetFileName(dir).Equals("Sinmai_Data", StringComparison.OrdinalIgnoreCase))
                AddDir(Combine(dir, "StreamingAssets"));
        }
        else if (Directory.Exists(full))
        {
            AddDir(full);                                                          // ...\StreamingAssets
            AddDir(Combine(full, "Sinmai_Data", "StreamingAssets"));               // ...\Package
            AddDir(Combine(full, "StreamingAssets"));                              // ...\Sinmai_Data
            AddDir(Combine(full, "Package", "Sinmai_Data", "StreamingAssets"));    // workspace root
            AddDir(Combine(full, "maimai1.71", "Package", "Sinmai_Data", "StreamingAssets"));
            // user selected a parent folder that contains the simulator folder (e.g. I:\maimai1.71)
            try
            {
                var n = 0;
                foreach (var child in Directory.EnumerateDirectories(full))
                {
                    if (++n > 60) break;
                    AddDir(Combine(child, "Package", "Sinmai_Data", "StreamingAssets"));
                    AddDir(Combine(child, "Sinmai_Data", "StreamingAssets"));
                }
            }
            catch
            {
                // ignore unreadable children
            }
        }
        else
        {
            error = "路径不存在：" + full;
            return false;
        }

        foreach (var cand in candidates)
        {
            try
            {
                var norm = Path.GetFullPath(cand);
                if (IsStreamingAssets(norm))
                {
                    streamingAssets = norm;
                    return true;
                }
            }
            catch
            {
                // try next candidate
            }
        }

        error = "未在该路径下找到舞萌 DX 日服数据。请填写模拟器根目录（包含 Package 文件夹）、Package 目录、Sinmai_Data\\StreamingAssets 目录，或 Sinmai.exe 文件路径。";
        return false;
    }

    private static string? Combine(params string?[] parts)
    {
        if (parts.Length == 0 || string.IsNullOrEmpty(parts[0])) return null;
        var cur = parts[0]!;
        foreach (var p in parts.Skip(1))
        {
            if (string.IsNullOrEmpty(p)) return null;
            cur = Path.Combine(cur, p!);
        }
        return cur;
    }

    // ---------------------------------------------------------------- config io
    private JsonObject ReadConfigObject()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return new JsonObject();
            var node = JsonNode.Parse(File.ReadAllText(ConfigPath, System.Text.Encoding.UTF8));
            return node as JsonObject ?? new JsonObject();
        }
        catch (Exception ex)
        {
            ConfigError = "读取 config.json 失败：" + ex.Message;
            return new JsonObject();
        }
    }

    private void WriteConfigObject(JsonObject obj)
    {
        Directory.CreateDirectory(DataDir);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    /// <summary>Persist a validated StreamingAssets path as the custom game path and apply it.</summary>
    public void SaveCustomGamePath(string streamingAssets)
    {
        var obj = ReadConfigObject();
        obj["streamingAssets"] = streamingAssets;
        obj.Remove("packageDir");
        WriteConfigObject(obj);
        AppliedFrom = "config";
        SetGame(streamingAssets);
    }

    /// <summary>Remove the custom path; fall back to auto-detection (may end up undetected).</summary>
    public void ClearCustomGamePath()
    {
        var obj = ReadConfigObject();
        var changed = obj.Remove("streamingAssets");
        changed |= obj.Remove("packageDir");
        if (changed) WriteConfigObject(obj);
        ResolveGame();
    }

    /// <summary>Set the in-memory game paths without touching config (used by auto/env paths).</summary>
    private void SetGame(string sa)
    {
        StreamingAssets = sa;
        try { PackageDir = Directory.GetParent(sa)?.Parent?.FullName; } catch { PackageDir = null; }
        GameError = null;
    }

    private void ResolveGame()
    {
        AppliedFrom = null;
        StreamingAssets = null;
        PackageDir = null;
        GameError = null;

        // 1) environment override (tests / advanced users)
        var envRaw = Environment.GetEnvironmentVariable("MAIDECK_STREAMING_ASSETS");
        if (!string.IsNullOrWhiteSpace(envRaw))
        {
            if (TryResolveGamePathInput(envRaw, out var fromEnv, out var envErr))
            {
                AppliedFrom = "env";
                SetGame(fromEnv);
                return;
            }
            GameError = "环境变量 MAIDECK_STREAMING_ASSETS 指向的目录无效：" + envErr;
            return;
        }

        // 2) custom path stored in config.json (<AppRoot>\data\config.json)
        var cfg = ReadConfigObject();
        var configured = cfg["streamingAssets"]?.GetValue<string>() ?? cfg["packageDir"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (TryResolveGamePathInput(configured, out var fromCfg, out var cfgErr))
            {
                AppliedFrom = "config";
                SetGame(fromCfg);
            }
            else
            {
                // Do not silently fall through to auto-detection: tell the user the saved path is stale
                // and let them fix it in Settings (the saved path remains in config until replaced).
                GameError = $"已保存的游戏路径当前不可用（{configured}）。请到「设置」中重新选择游戏路径。{cfgErr}";
            }
            return;
        }

        // 3) auto-detection around AppRoot / workspace
        var roots = new List<string>();
        var d = new DirectoryInfo(AppRoot);
        for (var i = 0; i < 4 && d is not null; i++, d = d.Parent) roots.Add(d.FullName);

        var candidates = new List<string>();
        foreach (var root in roots)
        {
            candidates.Add(Path.Combine(root, "Package", "Sinmai_Data", "StreamingAssets"));
            candidates.Add(Path.Combine(root, "Sinmai_Data", "StreamingAssets"));
            candidates.Add(Path.Combine(root, "maimai1.71", "Package", "Sinmai_Data", "StreamingAssets"));
            candidates.Add(Path.Combine(root, "StreamingAssets"));
        }
        var workspace = Directory.GetParent(AppRoot)?.FullName;
        foreach (var root in new[] { AppRoot, workspace })
        {
            if (string.IsNullOrEmpty(root)) continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    candidates.Add(Path.Combine(sub, "Package", "Sinmai_Data", "StreamingAssets"));
                    candidates.Add(Path.Combine(sub, "maimai1.71", "Package", "Sinmai_Data", "StreamingAssets"));
                    candidates.Add(Path.Combine(sub, "Sinmai_Data", "StreamingAssets"));
                }
            }
            catch
            {
                // ignore
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cand in candidates)
        {
            string full;
            try { full = Path.GetFullPath(cand); } catch { continue; }
            if (!seen.Add(full)) continue;
            if (IsStreamingAssets(full))
            {
                AppliedFrom = "auto";
                SetGame(full);
                return;
            }
        }

        GameError = "未检测到舞萌 DX 日服游戏数据。请到「设置 → 游戏数据」中填写游戏路径（模拟器根目录、Package 目录或 StreamingAssets 目录均可），或把 MaiDeck 放回模拟器文件夹内。";
    }
}
