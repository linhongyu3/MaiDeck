using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MaiDeck.Services;

/// <summary>One difficulty chart of a song (Music.xml &lt;notesData&gt;&lt;Notes&gt;).</summary>
public sealed class Chart
{
    public int Index { get; set; }
    public string Difficulty { get; set; } = "";
    public int Level { get; set; }
    public int LevelDecimal { get; set; }
    public double Constant { get; set; }
    public string LevelText { get; set; } = "0.0";
    public string Designer { get; set; } = "";
    public int NotesType { get; set; }
    public int MusicLevelId { get; set; }
    public int MaxNotes { get; set; }
    public bool Enabled { get; set; }
    public string Path { get; set; } = "";
    /// <summary>Display grade from MusicLevel table, e.g. "14", "14+".</summary>
    public string MusicLevelNum { get; set; } = "";

    public ChartDto ToDto() => new()
    {
        Index = Index,
        Difficulty = Difficulty,
        Level = Level,
        LevelDecimal = LevelDecimal,
        Constant = Constant,
        LevelText = LevelText,
        Notes = MaxNotes,
        Designer = Designer,
        Enabled = Enabled,
    };
}

/// <summary>A song parsed from a Music.xml file. Read-only snapshot.</summary>
public sealed class Song
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public double Bpm { get; set; }
    public string SortName { get; set; } = "";
    public int GenreId { get; set; }
    public string GenreName { get; set; } = "";
    public int Version { get; set; }
    public int AddVersionId { get; set; }
    public string AddVersionName { get; set; } = "";
    public int CueId { get; set; }
    public string CueName { get; set; } = "";
    public int MovieId { get; set; }
    public int LockType { get; set; }
    public string Dir { get; set; } = "";
    public string DataDir { get; set; } = "";
    public List<Chart> Charts { get; set; } = new();
    public string AudioKey { get; set; } = "";
    public bool AudioAvailable { get; set; }
    public string JacketFile { get; set; } = "";

    public Chart? GetChart(int index) => index >= 0 && index < Charts.Count ? Charts[index] : null;

    public SongBriefDto ToBrief() => new()
    {
        Id = Id,
        Title = Title,
        Artist = Artist,
        Bpm = Bpm,
        Genre = GenreName,
        GenreId = GenreId,
        VersionId = AddVersionId,
        VersionName = AddVersionName,
        AudioAvailable = AudioAvailable,
        Charts = Charts.Where(c => c.Enabled).Select(c => c.ToDto()).ToList(),
    };
}

public sealed class ChartDto
{
    public int Index { get; set; }
    public string Difficulty { get; set; } = "";
    public int Level { get; set; }
    public int LevelDecimal { get; set; }
    public double Constant { get; set; }
    public string LevelText { get; set; } = "";
    public int Notes { get; set; }
    public string Designer { get; set; } = "";
    public bool Enabled { get; set; }
}

public sealed class SongBriefDto
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public double Bpm { get; set; }
    public string Genre { get; set; } = "";
    public int GenreId { get; set; }
    public int VersionId { get; set; }
    public string VersionName { get; set; } = "";
    public bool AudioAvailable { get; set; }
    public string? Jacket { get; set; }
    public List<ChartDto> Charts { get; set; } = new();
}

public sealed class LatestVersionInfo
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int SongCount { get; set; }
}

/// <summary>
/// Read-only view of the local JP 1.71 song database.  Loads every
/// StreamingAssets/A###/music/*/Music.xml; later data directories override
/// earlier ones, mirroring Manager.DataManager.  A002 (MaiDeck's own custom
/// charts folder) is excluded by default.
/// </summary>
public sealed class Catalog
{
    public static readonly string[] DifficultyNames = { "BASIC", "ADVANCED", "EXPERT", "MASTER", "Re:MASTER" };
    private static readonly Regex DataDirRegex = new(@"^[AN]\d{3}$", RegexOptions.Compiled);

    public string StreamingAssets { get; }
    public Dictionary<int, Song> Songs { get; } = new();
    public List<string> DataDirs { get; } = new();
    public HashSet<string> AudioKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Errors { get; } = new();
    public LatestVersionInfo LatestVersion { get; private set; } = new();
    public Dictionary<int, string> GenreNames { get; } = new();
    public Dictionary<int, string> VersionNames { get; } = new();

    private readonly HashSet<string> _excludeDirs;
    private readonly bool _includeCustom;
    private readonly Dictionary<int, string> _versionNamesFromSongs = new();
    // (value, id, levelNum), sorted by value
    private readonly List<(int Value, int Id, string Num)> _levelTable = new();
    private readonly Dictionary<int, string> _levelNumById = new();

    public Catalog(string streamingAssets, IEnumerable<string>? excludeDirs = null, bool includeCustom = false)
    {
        StreamingAssets = streamingAssets;
        _excludeDirs = new HashSet<string>((excludeDirs ?? new[] { "A002" }).Select(d => d.ToUpperInvariant()));
        _includeCustom = includeCustom;
        Load();
    }

    // ------------------------------------------------------------------ load
    private void Load()
    {
        var entries = new List<DirectoryInfo>();
        try
        {
            var root = new DirectoryInfo(StreamingAssets);
            if (root.Exists)
            {
                entries.AddRange(root.EnumerateDirectories()
                    .Where(d => DataDirRegex.IsMatch(d.Name))
                    .OrderBy(d => d.Name, StringComparer.Ordinal));
            }
        }
        catch (Exception ex)
        {
            Errors.Add($"无法读取 StreamingAssets：{ex.Message}");
        }

        foreach (var entry in entries)
        {
            var upper = entry.Name.ToUpperInvariant();
            if (!_includeCustom && _excludeDirs.Contains(upper)) continue;
            DataDirs.Add(entry.Name);
            ScanAudio(entry.FullName);
        }

        foreach (var dname in DataDirs)
        {
            LoadGenres(Path.Combine(StreamingAssets, dname));
            LoadVersions(Path.Combine(StreamingAssets, dname));
        }
        LoadLevelTable();

        foreach (var dname in DataDirs)
        {
            var musicRoot = Path.Combine(StreamingAssets, dname, "music");
            if (!Directory.Exists(musicRoot)) continue;
            List<string> xmlFiles;
            try
            {
                xmlFiles = Directory.EnumerateFiles(musicRoot, "Music.xml", SearchOption.AllDirectories)
                    .OrderBy(p => p, StringComparer.Ordinal).ToList();
            }
            catch (Exception ex)
            {
                Errors.Add($"{dname}/music: {ex.Message}");
                continue;
            }
            foreach (var xmlPath in xmlFiles)
            {
                var song = ParseMusic(xmlPath, dname);
                if (song is not null) Songs[song.Id] = song;
            }
        }

        foreach (var song in Songs.Values)
        {
            song.AudioAvailable = AudioKeys.Contains(song.AudioKey);
        }

        ComputeLatestVersion();
    }

    private void ScanAudio(string dataDir)
    {
        var snd = Path.Combine(dataDir, "SoundData");
        if (!Directory.Exists(snd)) return;
        try
        {
            foreach (var p in Directory.EnumerateFiles(snd, "music*.awb", SearchOption.TopDirectoryOnly))
            {
                var stem = Path.GetFileNameWithoutExtension(p);
                if (!string.IsNullOrEmpty(stem)) AudioKeys.Add(stem);
            }
        }
        catch
        {
            // best effort
        }
    }

    private void LoadGenres(string dataDir)
    {
        var root = Path.Combine(dataDir, "musicGenre");
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var p in Directory.EnumerateFiles(root, "MusicGenre.xml", SearchOption.AllDirectories))
            {
                try
                {
                    var r = XDocument.Load(p).Root;
                    if (r is null) continue;
                    var gid = Int(r.Element("name")?.Element("id")?.Value);
                    var nm = Txt(r.Element("genreName"));
                    if (string.IsNullOrEmpty(nm)) nm = Txt(r.Element("name")?.Element("str"));
                    if (!string.IsNullOrEmpty(nm)) GenreNames[gid] = nm;
                }
                catch
                {
                    // skip malformed
                }
            }
        }
        catch
        {
            // best effort
        }
    }

    private void LoadVersions(string dataDir)
    {
        var root = Path.Combine(dataDir, "musicVersion");
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var p in Directory.EnumerateFiles(root, "MusicVersion.xml", SearchOption.AllDirectories))
            {
                try
                {
                    var r = XDocument.Load(p).Root;
                    if (r is null) continue;
                    var vid = Int(r.Element("name")?.Element("id")?.Value);
                    var nm = Txt(r.Element("name")?.Element("str"));
                    if (!string.IsNullOrEmpty(nm)) VersionNames[vid] = nm;
                }
                catch
                {
                    // skip malformed
                }
            }
        }
        catch
        {
            // best effort
        }
    }

    private void LoadLevelTable()
    {
        var rows = new Dictionary<int, (int Value, int Id, string Num)>();
        foreach (var dname in DataDirs)
        {
            var root = Path.Combine(StreamingAssets, dname, "musicLevel");
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "MusicLevel.xml", SearchOption.AllDirectories); }
            catch { continue; }
            foreach (var p in files)
            {
                try
                {
                    var r = XDocument.Load(p).Root;
                    if (r is null) continue;
                    var value = Int(r.Element("value")?.Value);
                    var lid = Int(r.Element("name")?.Element("id")?.Value);
                    var num = Txt(r.Element("levelNum"));
                    if (string.IsNullOrEmpty(num)) num = Txt(r.Element("genreName"));
                    rows[lid] = (value, lid, num);
                }
                catch
                {
                    // skip malformed
                }
            }
        }
        _levelTable.AddRange(rows.Values.OrderBy(t => t.Value));
        foreach (var row in _levelTable) _levelNumById[row.Id] = row.Num;
    }

    // ----------------------------------------------------------- music parsing
    private Song? ParseMusic(string xmlPath, string dataDirName)
    {
        try
        {
            var r = XDocument.Load(xmlPath).Root;
            if (r is null) return null;
            var sid = Int(r.Element("name")?.Element("id")?.Value);
            if (sid <= 0) return null;
            if (Bool(r.Element("disable")?.Value)) return null;

            var title = Txt(r.Element("name")?.Element("str"));
            var artist = Txt(r.Element("artistName")?.Element("str"));
            var genreId = Int(r.Element("genreName")?.Element("id")?.Value);
            var genreName = Txt(r.Element("genreName")?.Element("str"));
            if (string.IsNullOrEmpty(genreName) && GenreNames.TryGetValue(genreId, out var gn)) genreName = gn;

            var addNode = r.Element("AddVersion");
            var addVid = addNode is null ? 0 : Int(addNode.Element("id")?.Value);
            var addVname = addNode is null ? "" : Txt(addNode.Element("str"));
            if (string.IsNullOrEmpty(addVname) && VersionNames.TryGetValue(addVid, out var vn)) addVname = vn;

            var cueNode = r.Element("cueName");
            var cueId = cueNode is null ? sid : Int(cueNode.Element("id")?.Value);
            var cueName = cueNode is null ? title : Txt(cueNode.Element("str"));
            if (string.IsNullOrEmpty(cueName)) cueName = title;
            var movieNode = r.Element("movieName");
            var movieId = movieNode is null ? 0 : Int(movieNode.Element("id")?.Value);

            var charts = new List<Chart>();
            var noteElems = r.Element("notesData")?.Elements("Notes").ToList() ?? new List<XElement>();
            var count = Math.Max(5, noteElems.Count);
            for (var idx = 0; idx < count; idx++)
            {
                var diffName = idx < DifficultyNames.Length ? DifficultyNames[idx] : $"DIFF{idx}";
                if (idx < noteElems.Count)
                {
                    var n = noteElems[idx];
                    var level = Int(n.Element("level")?.Value);
                    var dec = Int(n.Element("levelDecimal")?.Value);
                    var constant = level > 0 ? Math.Round(level + dec / 10.0, 2) : 0.0;
                    charts.Add(new Chart
                    {
                        Index = idx,
                        Difficulty = diffName,
                        Level = level,
                        LevelDecimal = dec,
                        Constant = constant,
                        LevelText = $"{level}.{dec}",
                        Designer = Txt(n.Element("notesDesigner")?.Element("str")),
                        NotesType = Int(n.Element("notesType")?.Value),
                        MusicLevelId = Int(n.Element("musicLevelID")?.Value),
                        MaxNotes = Int(n.Element("maxNotes")?.Value),
                        Enabled = Bool(n.Element("isEnable")?.Value),
                        Path = Txt(n.Element("file")?.Element("path")),
                        MusicLevelNum = LevelNumFor(level, dec),
                    });
                }
                else
                {
                    charts.Add(new Chart { Index = idx, Difficulty = diffName });
                }
            }

            var song = new Song
            {
                Id = sid,
                Title = title,
                Artist = artist,
                Bpm = Dbl(r.Element("bpm")?.Value),
                SortName = Txt(r.Element("sortName")),
                GenreId = genreId,
                GenreName = genreName,
                Version = Int(r.Element("version")?.Value),
                AddVersionId = addVid,
                AddVersionName = addVname,
                CueId = cueId,
                CueName = cueName,
                MovieId = movieId,
                LockType = Int(r.Element("lockType")?.Value),
                Dir = Path.GetDirectoryName(xmlPath) ?? "",
                DataDir = dataDirName,
                Charts = charts,
                AudioKey = $"music{cueId:000000}",
                JacketFile = Txt(r.Element("jacketFile")),
            };
            if (!string.IsNullOrEmpty(addVname) && addVid > 0) _versionNamesFromSongs[addVid] = addVname;
            return song;
        }
        catch (Exception ex)
        {
            Errors.Add($"{dataDirName}/{Path.GetFileName(Path.GetDirectoryName(xmlPath))}: {ex.Message}");
            return null;
        }
    }

    private void ComputeLatestVersion()
    {
        if (Songs.Count == 0)
        {
            LatestVersion = new LatestVersionInfo();
            return;
        }
        var counts = new Dictionary<int, int>();
        foreach (var s in Songs.Values)
            counts[s.AddVersionId] = counts.TryGetValue(s.AddVersionId, out var c) ? c + 1 : 1;
        var latestId = counts.Keys.Max();
        var name = "";
        foreach (var s in Songs.Values)
        {
            if (s.AddVersionId == latestId && !string.IsNullOrEmpty(s.AddVersionName)) { name = s.AddVersionName; break; }
        }
        if (string.IsNullOrEmpty(name) && VersionNames.TryGetValue(latestId, out var vn)) name = vn;
        LatestVersion = new LatestVersionInfo { Id = latestId, Name = name, SongCount = counts[latestId] };
    }

    // ----------------------------------------------------------- level helpers
    /// <summary>Display grade from MusicLevel table, e.g. (14, 0) -> "14", (14, 7) -> "14+".</summary>
    public string LevelNumFor(int level, int dec)
    {
        var val = level * 10 + Math.Clamp(dec, 0, 9);
        string? best = null;
        foreach (var (value, _id, num) in _levelTable)
        {
            if (value <= val) best = num; else break;
        }
        if (!string.IsNullOrEmpty(best)) return best;
        return dec >= 6 ? $"{level}+" : level.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>MusicLevel id whose value is the greatest &lt;= level*10+dec.</summary>
    public int MusicLevelId(int level, int dec)
    {
        var val = level * 10 + Math.Clamp(dec, 0, 9);
        var bestId = 0;
        foreach (var (value, lid, _num) in _levelTable)
        {
            if (value <= val) bestId = lid; else break;
        }
        if (bestId != 0) return bestId;
        if (level <= 6) return level;
        return 2 * level - 7 + (dec >= 6 ? 1 : 0);
    }

    public string LevelNumById(int levelId) => _levelNumById.TryGetValue(levelId, out var n) ? n : "";

    // --------------------------------------------------------------- accessors
    public Song? GetSong(int musicId) => Songs.TryGetValue(musicId, out var s) ? s : null;

    public IEnumerable<int> SongIds() => Songs.Keys;
    public IEnumerable<int> AudioIds() => Songs.Values.Where(s => s.AudioAvailable).Select(s => s.Id);

    public string VersionName(int versionId)
    {
        if (_versionNamesFromSongs.TryGetValue(versionId, out var n) && !string.IsNullOrEmpty(n)) return n;
        return VersionNames.TryGetValue(versionId, out var vn) ? vn : "";
    }

    /// <summary>Search by title / artist / id. Returns page items and total matches.</summary>
    public (List<Song> Items, int Total) Search(string? q, int limit = 30)
    {
        q = (q ?? "").Trim();
        limit = Math.Clamp(limit, 1, 100);
        var songs = Songs.Values.ToList();
        if (q.Length == 0)
        {
            songs.Sort((a, b) =>
            {
                var c = b.AddVersionId.CompareTo(a.AddVersionId);
                return c != 0 ? c : b.Id.CompareTo(a.Id);
            });
            return (songs.Take(limit).ToList(), songs.Count);
        }

        var ql = q.ToLowerInvariant();
        var isDigits = ql.All(char.IsDigit);
        var qid = isDigits ? int.Parse(ql, CultureInfo.InvariantCulture) : -1;
        var scored = new List<(int NegScore, int NegVer, int NegId, Song Song)>();
        foreach (var s in songs)
        {
            var titleL = s.Title.ToLowerInvariant();
            var artistL = s.Artist.ToLowerInvariant();
            var score = 0;
            if (isDigits && qid == s.Id) score = 100;
            else if (titleL == ql) score = 90;
            else if (titleL.StartsWith(ql, StringComparison.Ordinal)) score = 80;
            else if (titleL.Contains(ql, StringComparison.Ordinal)) score = 60;
            else if (artistL.Contains(ql, StringComparison.Ordinal)) score = 40;
            else if (!string.IsNullOrEmpty(s.SortName) && s.SortName.ToLowerInvariant().Contains(ql, StringComparison.Ordinal)) score = 30;
            if (score > 0) scored.Add((-score, -s.AddVersionId, -s.Id, s));
        }
        scored.Sort((a, b) =>
        {
            var c = a.NegScore.CompareTo(b.NegScore);
            if (c != 0) return c;
            c = a.NegVer.CompareTo(b.NegVer);
            if (c != 0) return c;
            return a.NegId.CompareTo(b.NegId);
        });
        return (scored.Take(limit).Select(t => t.Song).ToList(), scored.Count);
    }

    // ------------------------------------------------------------- primitives
    private static string Txt(XElement? el) => el?.Value?.Trim() ?? "";

    private static int Int(string? s) => int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double Dbl(string? s) => double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0.0;

    private static bool Bool(string? s) => string.Equals((s ?? "").Trim(), "true", StringComparison.OrdinalIgnoreCase);
}
