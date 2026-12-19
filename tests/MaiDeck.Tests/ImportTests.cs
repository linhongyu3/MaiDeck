using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Tests;

public static class ImportTests
{
    private static readonly Lazy<Catalog> CatalogLazy = new(() => new Catalog(TestEnv.RealStreamingAssets()));
    private static Catalog Cat => CatalogLazy.Value;

    private sealed class Sandbox : IDisposable
    {
        public required string Root { get; init; }
        public required string StreamingAssets { get; init; }
        public required string DataDir { get; init; }
        public required string AssetsDir { get; init; }
        public required ChartImportService Mgr { get; init; }
        public string A002 => Path.Combine(StreamingAssets, "A002");

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static Sandbox NewSandbox()
    {
        var root = TestEnv.TempDir("maideck-import-");
        var sa = Path.Combine(root, "SA");
        Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
        var dataDir = Path.Combine(root, "data");
        var assetsDir = Path.Combine(TestEnv.WorkspaceRoot(), "MaiDeck", "app", "assets");
        var mgr = new ChartImportService(sa, dataDir, assetsDir, Cat);
        return new Sandbox { Root = root, StreamingAssets = sa, DataDir = dataDir, AssetsDir = assetsDir, Mgr = mgr };
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", name));

    private static byte[] ZipBytes(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private const string ComplexMaidata = """
&title=测试曲
&artist=测试艺术家
&des=测试谱师
&bpm=150
&lv_2=4
&lv_3=8+
&lv_4=12
&lv_5=13.7
&lv_6=14.5
&inote_2=(150){4}1,2,3,4,
&inote_3=(150){4}1/2,3/4,5h[4:3]/6,7-4[4:3],8,1/2,3/4,5/6,7/8,
&inote_4=(150){4}C1/2,3/4,5h[4:3]/6,7-4[4:3],8,1/2,3/4,5/6,7/8,
&inote_5=(150){4}1b/2,3/4,5h[4:3]/6,7-4[4:3],8,1/2,3/4,5/6,7/8,
&inote_6=(150){4}1/2,3/4,5h[4:3]/6,7-4[4:3],8,1/2,3/4,5/6,7/8,
""";

    private static string X(XElement root, string path)
    {
        var cur = root;
        foreach (var part in path.Split('/'))
        {
            var next = cur.Element(part);
            if (next is null) return "";
            cur = next;
        }
        return cur.Value.Trim();
    }

    private static List<ImportChartOption> OptionsFrom(ImportAnalysis a, double? constantOverride = null) =>
        a.Charts.Select(c => new ImportChartOption
        {
            SourceFile = c.SourceFile,
            DifficultyIndex = c.DifficultyIndex,
            Constant = constantOverride ?? c.Constant ?? 12.0,
            Designer = "测试谱师",
        }).ToList();

    private static T Throws<T>(Action act, string? expectedCode = null, int? expectedStatus = null) where T : Exception
    {
        var ex = Assert.Throws<T>(act);
        if (expectedCode is not null)
        {
            var code = ex.GetType().GetProperty("Code")?.GetValue(ex) as string;
            Assert.Equal(expectedCode, code, "error code");
        }
        if (expectedStatus is not null)
        {
            var st = ex.GetType().GetProperty("HttpStatus")?.GetValue(ex);
            Assert.Equal(expectedStatus.Value, Convert.ToInt32(st), "http status");
        }
        return ex;
    }

    private static string Ctx(Exception ex) => ex.GetType().GetProperty("Code")?.GetValue(ex) as string ?? "";

    // ===================================================================== tests

    public static void Converter_IsAvailable_AndReportsVersion()
    {
        using var sb = NewSandbox();
        var ci = sb.Mgr.ConverterInfo();
        Assert.True(ci.Available, "MuConvert should be available: " + ci.Error);
        Assert.Equal("0.4.2", ci.Version);
        Assert.True(ci.License == "LGPL-3.0");
    }

    public static void SimaiImport_EndToEnd_FiveDifficulties()
    {
        using var sb = NewSandbox();
        var defaultCover = File.ReadAllBytes(Path.Combine(sb.AssetsDir, "default_cover.png"));
        var zip = ZipBytes(
            ("maidata.txt", Encoding.UTF8.GetBytes(ComplexMaidata)),
            ("bg.png", defaultCover),
            ("track.mp3", new byte[] { 1, 2, 3, 4, 5 }));
        var token = sb.Mgr.Upload("complex_song.zip", zip);
        Assert.Equal(32, token.Length);

        var a = sb.Mgr.Analyze(token);
        Assert.Equal("simai", a.SourceType);
        Assert.Equal("测试曲", a.Title);
        Assert.Equal("测试艺术家", a.Artist);
        Assert.Equal("测试谱师", a.Designer);
        Assert.Equal(150.0, a.Bpm);
        Assert.True(a.HasAudio, "track.mp3 should be detected");
        Assert.True(a.JacketUrl is not null, "jacket url expected");
        Assert.Equal(5, a.Charts.Count);
        Assert.SequenceEqual(new[] { 0, 1, 2, 3, 4 }, a.Charts.Select(c => c.DifficultyIndex));
        Assert.SequenceEqual(new[] { 2, 3, 4, 5, 6 }, a.Charts.Select(c => c.MaidataLevel!.Value));
        var expectedConstants = new[] { 4.0, 8.5, 12.0, 13.7, 14.5 };
        Assert.SequenceEqual(expectedConstants, a.Charts.Select(c => c.Constant!.Value));
        Assert.SequenceEqual(new[] { 4, 17, 17, 17, 17 }, a.Charts.Select(c => c.Notes));
        Assert.True(a.Charts.All(c => c.Included));
        Assert.True(a.Charts.All(c => c.SourceFile.StartsWith("work/lv_")), "converted files staged in work/");
        Assert.Equal(0, a.Errors.Count);

        var stagedJacket = sb.Mgr.GetStagedJacket(token);
        Assert.NotNull(stagedJacket);
        Assert.SequenceEqual(defaultCover, stagedJacket!);

        // commit: reuse "Dear Player 2" (musicId 12023, cueId 2023) audio
        var src = Cat.GetSong(12023)!;
        var result = sb.Mgr.Commit(token, new ImportCommitOptions
        {
            Title = "测试曲",
            Artist = "测试艺术家",
            Designer = "测试谱师",
            Bpm = 150,
            GenreId = 105,
            AudioSourceId = 12023,
            Charts = OptionsFrom(a),
        });
        Assert.Equal(200001, result.MusicId, "first custom id");
        Assert.Equal("测试曲", result.Title);
        Assert.Equal("Dear Player 2", result.AudioSourceTitle);
        Assert.Equal(12023, result.AudioSourceId);
        Assert.Equal(5, result.Charts.Count);
        Assert.Equal("A002\\music\\music200001", result.InstalledPath);
        var warnings = result.Warnings;

        var songDir = Path.Combine(sb.A002, "music", "music200001");
        var xmlPath = Path.Combine(songDir, "Music.xml");
        Assert.FileExists(xmlPath);
        for (var i = 0; i < 5; i++) Assert.FileExists(Path.Combine(songDir, $"200001_{i:00}.ma2"));
        Assert.False(File.Exists(Path.Combine(songDir, "200001_05.ma2")), "no 6th difficulty file");
        var xml = XDocument.Load(xmlPath).Root!;
        Assert.Equal("music200001", X(xml, "dataName"));
        Assert.Equal("200001", X(xml, "name/id"));
        Assert.Equal("测试曲", X(xml, "name/str"));
        Assert.Equal("测试艺术家", X(xml, "artistName/str"));
        Assert.Equal("150", X(xml, "bpm"), "bpm must be an integer");
        Assert.Equal("105", X(xml, "genreName/id"));
        Assert.Equal("27000", X(xml, "version"));
        Assert.Equal("27", X(xml, "AddVersion/id"));
        Assert.Equal("MAGiCAL", X(xml, "AddVersion/str"));
        Assert.Equal("false", X(xml, "disable"));
        Assert.Equal("0", X(xml, "lockType"));
        Assert.Equal("1", X(xml, "eventName/id"), "eventName 1 = always open");
        Assert.Equal("無期限常時解放", X(xml, "eventName/str"));
        Assert.Equal("0", X(xml, "eventName2/id"));
        Assert.Equal(src.CueId.ToString(), X(xml, "cueName/id"), "cueName.id must be the source cue id, not music id");
        Assert.Equal(src.CueName, X(xml, "cueName/str"));
        Assert.Equal("0", X(xml, "movieName/id"));
        Assert.Equal("0", X(xml, "subLockType"), "Re:MASTER present -> subLockType 0");
        Assert.Equal("1", X(xml, "subEventName/id"), "Re:MASTER present -> subEventName 1");
        Assert.Equal("", X(xml, "jacketFile"));
        var notes = xml.Element("notesData")!.Elements("Notes").ToList();
        Assert.Equal(6, notes.Count);
        for (var i = 0; i < 5; i++)
        {
            var n = notes[i];
            Assert.Equal("true", n.Element("isEnable")!.Value);
            Assert.Equal($"200001_{i:00}.ma2", X(n, "file/path"));
            var level = int.Parse(X(n, "level"));
            var dec = int.Parse(X(n, "levelDecimal"));
            Assert.Equal(expectedConstants[i], Math.Round(level + dec / 10.0, 1));
            Assert.Equal(Cat.MusicLevelId(level, dec).ToString(), X(n, "musicLevelID"));
            Assert.Equal(a.Charts[i].Notes.ToString(), X(n, "maxNotes"));
            Assert.Equal("测试谱师", X(n, "notesDesigner/str"));
            Assert.Equal("0", X(n, "notesType"));
        }
        Assert.Equal("false", notes[5].Element("isEnable")!.Value);
        // specific level mappings from the JP table: 8.5 -> 8, 13.7 -> 13+, 14.5 -> 14
        Assert.Equal("8", X(notes[1], "level"));
        Assert.Equal("5", X(notes[1], "levelDecimal"));
        Assert.Equal("13", X(notes[3], "level"));
        Assert.Equal("7", X(notes[3], "levelDecimal"));
        Assert.Equal("20", X(notes[3], "musicLevelID"));
        Assert.Equal("21", X(notes[4], "musicLevelID"));

        // jacket: full id + game's mod-10000 alias, both equal to the uploaded image
        var j1 = Path.Combine(sb.A002, "LocalAssets", "200001.png");
        var j2 = Path.Combine(sb.A002, "LocalAssets", "000001.png");
        Assert.FileExists(j1);
        Assert.FileExists(j2);
        Assert.SequenceEqual(defaultCover, File.ReadAllBytes(j1));
        Assert.SequenceEqual(defaultCover, File.ReadAllBytes(j2));

        // list
        var items = sb.Mgr.ListCustom();
        Assert.Equal(1, items.Count);
        Assert.Equal(200001, items[0].MusicId);
        Assert.Equal("测试曲", items[0].Title);
        Assert.Equal("Dear Player 2", items[0].AudioSourceTitle);
        Assert.Equal("/api/jacket/200001", items[0].JacketUrl);
        Assert.Equal(5, items[0].Charts.Count);
        Assert.Equal("Re:MASTER", items[0].Charts[4].Difficulty);

        // idempotent commit with same token returns the same result and does not duplicate
        var again = sb.Mgr.Commit(token, new ImportCommitOptions { Title = "x", AudioSourceId = 8, Charts = OptionsFrom(a) });
        Assert.Equal(200001, again.MusicId);
        Assert.Equal(1, sb.Mgr.ListCustom().Count);

        // remove
        sb.Mgr.RemoveCustom(200001);
        Assert.False(Directory.Exists(songDir));
        Assert.False(File.Exists(j1));
        Assert.False(File.Exists(j2));
        Assert.Equal(0, sb.Mgr.ListCustom().Count);
        var nf = Throws<ImportException>(() => sb.Mgr.RemoveCustom(200001), "NOT_FOUND", 404);
        Assert.Equal(404, nf.HttpStatus);
    }

    public static void Ma2Import_UsesCueId_AndSkipsAliasCollisions()
    {
        using var sb = NewSandbox();
        var m4 = Fixture("sample_04.ma2");
        var m5 = Fixture("sample_05.ma2");
        var zip = ZipBytes(("My MA2 Song_02.ma2", m4), ("My MA2 Song_03.ma2", m5));
        var token = sb.Mgr.Upload("My MA2 Song.zip", zip);
        var a = sb.Mgr.Analyze(token);
        Assert.Equal("ma2", a.SourceType);
        Assert.Equal("My MA2 Song", a.Title, "title from zip name");
        Assert.Equal(2, a.Charts.Count);
        Assert.SequenceEqual(new[] { 2, 3 }, a.Charts.Select(c => c.DifficultyIndex));
        Assert.True(a.Charts.All(c => c.Constant is null), "no Music.xml -> constant unknown");
        Assert.True(a.Charts.All(c => c.Notes > 0));
        Assert.True(a.Warnings.Any(w => w.Contains("Music.xml")), "warning about missing Music.xml");
        Assert.Null(a.JacketUrl);

        var src = Cat.GetSong(8)!; // True Love Song, cueId 8, audio available
        var result = sb.Mgr.Commit(token, new ImportCommitOptions
        {
            Title = "MA2 测试曲",
            Artist = "MA2 艺术家",
            Designer = "MA2 谱师",
            Bpm = 176.5,
            GenreId = 102,
            AudioSourceId = 8,
            Charts = new List<ImportChartOption>
            {
                new() { SourceFile = a.Charts[0].SourceFile, DifficultyIndex = 2, Constant = 12.5, Designer = "谱师A" },
                new() { SourceFile = a.Charts[1].SourceFile, DifficultyIndex = 3, Constant = 13.7, Designer = "谱师B" },
            },
        });
        Assert.Equal(200001, result.MusicId);
        Assert.True(result.Warnings.Any(w => w.Contains("176.5") && w.Contains("177")), "fractional BPM warning expected");
        var xmlPath = Path.Combine(sb.A002, "music", "music200001", "Music.xml");
        var xml = XDocument.Load(xmlPath).Root!;
        Assert.Equal("177", X(xml, "bpm"), "BPM rounded to integer");
        Assert.Equal(src.CueId.ToString(), X(xml, "cueName/id"));
        Assert.Equal("102", X(xml, "genreName/id"));
        Assert.Equal("niconico＆ボーカロイド", X(xml, "genreName/str"));
        Assert.Equal("177", X(xml, "bpm"));
        Assert.Equal("1", X(xml, "subLockType"), "no Re:MASTER -> subLockType 1");
        Assert.Equal("0", X(xml, "subEventName/id"), "no Re:MASTER -> subEventName 0");
        var notes = xml.Element("notesData")!.Elements("Notes").ToList();
        Assert.Equal("false", notes[0].Element("isEnable")!.Value);
        Assert.Equal("false", notes[1].Element("isEnable")!.Value);
        Assert.Equal("true", notes[2].Element("isEnable")!.Value);
        Assert.Equal("true", notes[3].Element("isEnable")!.Value);
        Assert.Equal("谱师A", X(notes[2], "notesDesigner/str"));
        Assert.Equal("谱师B", X(notes[3], "notesDesigner/str"));
        Assert.Equal("12", X(notes[2], "level"));
        Assert.Equal("5", X(notes[2], "levelDecimal"));
        Assert.Equal("13", X(notes[3], "level"));
        Assert.Equal("7", X(notes[3], "levelDecimal"));
        Assert.Equal(a.Charts[0].Notes.ToString(), X(notes[2], "maxNotes"));
        Assert.Equal(a.Charts[1].Notes.ToString(), X(notes[3], "maxNotes"));
        Assert.FileExists(Path.Combine(sb.A002, "music", "music200001", "200001_02.ma2"));
        Assert.FileExists(Path.Combine(sb.A002, "music", "music200001", "200001_03.ma2"));
        Assert.False(File.Exists(Path.Combine(sb.A002, "music", "music200001", "200001_00.ma2")));
        // default jacket used when package has no image
        var defaultCover = File.ReadAllBytes(Path.Combine(sb.AssetsDir, "default_cover.png"));
        Assert.SequenceEqual(defaultCover, File.ReadAllBytes(Path.Combine(sb.A002, "LocalAssets", "200001.png")));
        Assert.SequenceEqual(defaultCover, File.ReadAllBytes(Path.Combine(sb.A002, "LocalAssets", "000001.png")));

        // ---- further imports: ids 200002..200007 are free, 200008/200009 collide with official aliases 8/9 -> jump to 200010
        var ids = new List<int> { 200001 };
        for (var i = 0; i < 8; i++)
        {
            ids.Add(CommitSimpleMa2(sb, m4, $"简单谱面 {i}"));
        }
        Assert.SequenceEqual(new[] { 200001, 200002, 200003, 200004, 200005, 200006, 200007, 200010, 200011 }, ids);
        // alias 000008 must never be written by us (official jacket)
        Assert.False(File.Exists(Path.Combine(sb.A002, "LocalAssets", "000008.png")));
        Assert.False(File.Exists(Path.Combine(sb.A002, "LocalAssets", "000009.png")));
        Assert.FileExists(Path.Combine(sb.A002, "LocalAssets", "000007.png"));
        Assert.FileExists(Path.Combine(sb.A002, "LocalAssets", "000010.png"));
        var list = sb.Mgr.ListCustom();
        Assert.Equal(9, list.Count);
        Assert.True(list.Any(x => x.MusicId == 200010), "200010 should exist");
        Assert.False(list.Any(x => x.MusicId == 200008), "200008 should have been skipped");

        // remove the skipped-alias item removes alias 000010 only
        sb.Mgr.RemoveCustom(200010);
        Assert.False(File.Exists(Path.Combine(sb.A002, "LocalAssets", "000010.png")));
        Assert.False(Directory.Exists(Path.Combine(sb.A002, "music", "music200010")));
        Assert.Equal(8, sb.Mgr.ListCustom().Count);
    }

    private static int CommitSimpleMa2(Sandbox sb, byte[] ma2, string title)
    {
        var token = sb.Mgr.Upload("simple.zip", ZipBytes(("simple_03.ma2", ma2)));
        var a = sb.Mgr.Analyze(token);
        var r = sb.Mgr.Commit(token, new ImportCommitOptions
        {
            Title = title,
            Artist = "艺术家",
            Designer = "谱师",
            Bpm = 120,
            AudioSourceId = 8,
            Charts = new List<ImportChartOption>
            {
                new() { SourceFile = a.Charts[0].SourceFile, DifficultyIndex = 3, Constant = 12.0, Designer = "谱师" },
            },
        });
        return r.MusicId;
    }

    public static void Ma2WithMusicXml_ReadsMetadataAndConstants()
    {
        using var sb = NewSandbox();
        var noteXml = string.Join("", Enumerable.Range(0, 6).Select(i =>
        {
            var enabled = i == 2;
            return $"<Notes><file><path>{(enabled ? "song_02.ma2" : $"none_{i:00}.ma2")}</path></file>" +
                   $"<level>{(enabled ? 11 : 0)}</level><levelDecimal>{(enabled ? 5 : 0)}</levelDecimal>" +
                   $"<notesDesigner><id>{(enabled ? 999 : 0)}</id><str>{(enabled ? "XML谱师" : "")}</str></notesDesigner>" +
                   $"<notesType>0</notesType><musicLevelID>{(enabled ? 16 : 0)}</musicLevelID>" +
                   $"<maxNotes>{(enabled ? 17 : 0)}</maxNotes><isEnable>{(enabled ? "true" : "false")}</isEnable></Notes>";
        }));
        var xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><MusicData><name><id>1</id><str>XML曲</str></name>" +
                  "<artistName><id>1</id><str>XML艺术家</str></artistName><bpm>162</bpm>" +
                  $"<notesData>{noteXml}</notesData></MusicData>";
        var zip = ZipBytes(
            ("Music.xml", Encoding.UTF8.GetBytes(xml)),
            ("song_02.ma2", Fixture("sample_04.ma2")));
        var token = sb.Mgr.Upload("xml_pack.zip", zip);
        var a = sb.Mgr.Analyze(token);
        Assert.Equal("ma2", a.SourceType);
        Assert.Equal("XML曲", a.Title);
        Assert.Equal("XML艺术家", a.Artist);
        Assert.Equal("XML谱师", a.Designer);
        Assert.Equal(162.0, a.Bpm);
        Assert.Equal(1, a.Charts.Count);
        Assert.Equal(2, a.Charts[0].DifficultyIndex);
        Assert.Equal(11.5, a.Charts[0].Constant);
        Assert.True(a.Charts[0].Notes > 0);

        var r = sb.Mgr.Commit(token, new ImportCommitOptions
        {
            Title = "XML曲",
            Artist = "XML艺术家",
            Designer = "XML谱师",
            Bpm = 162,
            GenreId = 105,
            AudioSourceId = 12023,
            Charts = OptionsFrom(a),
        });
        var root = XDocument.Load(Path.Combine(sb.A002, "music", $"music{r.MusicId:000000}", "Music.xml")).Root!;
        var notes = root.Element("notesData")!.Elements("Notes").ToList();
        Assert.Equal("11", X(notes[2], "level"));
        Assert.Equal("5", X(notes[2], "levelDecimal"));
        Assert.Equal(Cat.MusicLevelId(11, 5).ToString(), X(notes[2], "musicLevelID"));
        Assert.Equal("false", notes[0].Element("isEnable")!.Value);
        Assert.Equal("true", notes[2].Element("isEnable")!.Value);
    }

    public static void AnalyzeFromLocalDirectory_AndZipPath()
    {
        using var sb = NewSandbox();
        var dir = Path.Combine(sb.Root, "my_local_chart");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "maidata.txt"), ComplexMaidata, new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(dir, "bg.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
        File.WriteAllBytes(Path.Combine(dir, "track.wav"), new byte[64]);

        var a = sb.Mgr.Analyze(path: dir);
        Assert.Equal("simai", a.SourceType);
        Assert.Equal("测试曲", a.Title);
        Assert.True(a.HasAudio);
        Assert.NotNull(a.JacketUrl);
        Assert.Equal(5, a.Charts.Count);
        var jacket = sb.Mgr.GetStagedJacket(a.Token);
        Assert.NotNull(jacket);
        Assert.True(jacket![0] == 0xFF && jacket[1] == 0xD8, "jpg staged");
        // commit works for path-based staging too
        var r = sb.Mgr.Commit(a.Token, new ImportCommitOptions
        {
            Title = "本地谱", Artist = "A", Designer = "D", Bpm = 150, AudioSourceId = 12023,
            Charts = OptionsFrom(a),
        });
        Assert.Equal(200001, r.MusicId);
        Assert.FileExists(Path.Combine(sb.A002, "LocalAssets", "200001.jpg"), "jpg jacket keeps jpg extension");

        // zip path (no upload)
        var zipPath = Path.Combine(sb.Root, "pack.zip");
        File.WriteAllBytes(zipPath, ZipBytes(("maidata.txt", Encoding.UTF8.GetBytes(ComplexMaidata))));
        var a2 = sb.Mgr.Analyze(path: zipPath);
        Assert.Equal("simai", a2.SourceType);
        Assert.Equal("测试曲", a2.Title);
        Assert.Null(a2.JacketUrl);

        // single maidata.txt file path
        var txtPath = Path.Combine(sb.Root, "maidata.txt");
        File.WriteAllText(txtPath, ComplexMaidata, new UTF8Encoding(false));
        var a3 = sb.Mgr.Analyze(path: txtPath);
        Assert.Equal("simai", a3.SourceType);
        Assert.Equal(5, a3.Charts.Count);
    }

    public static void CommitValidation_RejectsBadInput_WithoutWriting()
    {
        using var sb = NewSandbox();
        var token = sb.Mgr.Upload("v.zip", ZipBytes(("maidata.txt", Encoding.UTF8.GetBytes(ComplexMaidata))));
        var a = sb.Mgr.Analyze(token);
        Assert.Equal(5, a.Charts.Count);
        var good = OptionsFrom(a);
        ImportCommitOptions Base(Action<ImportCommitOptions>? tweak = null)
        {
            var o = new ImportCommitOptions
            {
                Title = "合法标题", Artist = "A", Designer = "D", Bpm = 150, GenreId = 105, AudioSourceId = 12023,
                Charts = good.Select(c => new ImportChartOption { SourceFile = c.SourceFile, DifficultyIndex = c.DifficultyIndex, Constant = c.Constant, Designer = c.Designer }).ToList(),
            };
            tweak?.Invoke(o);
            return o;
        }

        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Title = "   ")), "INVALID_TITLE", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.AudioSourceId = null)), "AUDIO_SOURCE_REQUIRED", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.AudioSourceId = 999999)), "AUDIO_SOURCE_NOT_FOUND", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.AudioSourceId = 12019)), "AUDIO_UNAVAILABLE", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Charts![0].Constant = 0.5)), "INVALID_CONSTANT", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Charts![0].Constant = 16.0)), "INVALID_CONSTANT", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Charts = new List<ImportChartOption>())), "NO_CHARTS", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Charts![1].DifficultyIndex = 0)), "DUPLICATE_DIFFICULTY", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Charts![0].SourceFile = "nope.ma2")), "CHART_NOT_FOUND", 422);
        Throws<ImportException>(() => sb.Mgr.Commit(token, Base(o => o.Bpm = 5)), "INVALID_BPM", 422);
        Throws<ImportException>(() => sb.Mgr.Commit("not-a-token", Base()), "BAD_REQUEST", 400);
        Throws<ImportException>(() => sb.Mgr.Commit(new string('a', 32), Base()), "STAGING_NOT_FOUND", 404);

        // nothing was written by any of the failed attempts
        Assert.False(Directory.Exists(Path.Combine(sb.A002, "music")), "no music dir should be created");
        Assert.Equal(0, sb.Mgr.ListCustom().Count);

        // the same staging token can still be committed successfully afterwards
        var r = sb.Mgr.Commit(token, Base());
        Assert.Equal(200001, r.MusicId);
        Assert.Equal(1, sb.Mgr.ListCustom().Count);
    }

    public static void Commit_RollsBack_WhenWriteFailsMidway()
    {
        using var sb = NewSandbox();
        var token = sb.Mgr.Upload("rb.zip", ZipBytes(("maidata.txt", Encoding.UTF8.GetBytes(ComplexMaidata))));
        var a = sb.Mgr.Analyze(token);
        // Sabotage: A002/LocalAssets exists as a FILE so writing the jacket fails after the song folder was moved in.
        Directory.CreateDirectory(sb.A002);
        var blocker = Path.Combine(sb.A002, "LocalAssets");
        File.WriteAllText(blocker, "blocker");
        var options = new ImportCommitOptions
        {
            Title = "回滚测试", Artist = "A", Designer = "D", Bpm = 150, AudioSourceId = 12023, Charts = OptionsFrom(a),
        };
        var ex = Assert.Throws<ImportException>(() => sb.Mgr.Commit(token, options));
        Assert.Equal("IMPORT_FAILED", Ctx(ex), "expected wrapped failure: " + ex.Message);
        Assert.False(Directory.Exists(Path.Combine(sb.A002, "music", "music200001")), "song dir must be rolled back");
        Assert.Equal(0, sb.Mgr.ListCustom().Count);
        Assert.False(File.Exists(Path.Combine(sb.DataDir, "manifest.json")) && File.ReadAllText(Path.Combine(sb.DataDir, "manifest.json")).Contains("回滚测试"));

        // fix the blocker -> same token commits cleanly and reuses id 200001
        File.Delete(blocker);
        var r = sb.Mgr.Commit(token, options);
        Assert.Equal(200001, r.MusicId);
        Assert.Equal(1, sb.Mgr.ListCustom().Count);
    }

    public static void Analyze_RejectsInvalidPackages()
    {
        using var sb = NewSandbox();
        // unsupported upload extension
        Throws<ImportException>(() => sb.Mgr.Upload("bad.exe", new byte[] { 1, 2, 3 }), "UNSUPPORTED_FILE", 400);
        Throws<ImportException>(() => sb.Mgr.Upload("empty.zip", Array.Empty<byte>()), "BAD_REQUEST", 400);
        // zip without maidata / ma2
        var t1 = sb.Mgr.Upload("readme.zip", ZipBytes(("readme.md", Encoding.UTF8.GetBytes("hello"))));
        Throws<ImportException>(() => sb.Mgr.Analyze(t1), "IMPORT_ERROR", 422);
        // path traversal entry
        var evil = ZipBytes(("../evil.txt", Encoding.UTF8.GetBytes("&title=x")));
        var t2 = sb.Mgr.Upload("evil.zip", evil);
        Throws<ImportException>(() => sb.Mgr.Analyze(t2), "IMPORT_ERROR", 422);
        Assert.False(File.Exists(Path.Combine(sb.Root, "evil.txt")));
        // bad tokens / missing staging
        Throws<ImportException>(() => sb.Mgr.Analyze(token: "zzz"), "BAD_REQUEST", 400);
        Throws<ImportException>(() => sb.Mgr.Analyze(token: new string('b', 32)), "STAGING_NOT_FOUND", 404);
        // nonexistent local path
        Throws<ImportException>(() => sb.Mgr.Analyze(path: Path.Combine(sb.Root, "does-not-exist")), "NOT_FOUND", 404);
        // maidata without any &inote_N
        var t3 = sb.Mgr.Upload("nocharts.zip", ZipBytes(("maidata.txt", Encoding.UTF8.GetBytes("&title=No Charts\n&artist=x\n"))));
        Throws<ImportException>(() => sb.Mgr.Analyze(t3), "IMPORT_ERROR", 422);
        Assert.Equal(0, sb.Mgr.ListCustom().Count);
    }

    public static void RemoveCustom_DoesNotDeleteAnythingOutsideA002()
    {
        using var sb = NewSandbox();
        // put a decoy official-ish file under A000; removal must never touch it
        var decoy = Path.Combine(sb.StreamingAssets, "A000", "music", "music000008");
        Directory.CreateDirectory(decoy);
        var decoyFile = Path.Combine(decoy, "keep.txt");
        File.WriteAllText(decoyFile, "official data");

        var token = sb.Mgr.Upload("x.zip", ZipBytes(("maidata.txt", Encoding.UTF8.GetBytes(ComplexMaidata))));
        var a = sb.Mgr.Analyze(token);
        var r = sb.Mgr.Commit(token, new ImportCommitOptions
        {
            Title = "删除测试", Artist = "A", Designer = "D", Bpm = 150, AudioSourceId = 12023, Charts = OptionsFrom(a),
        });
        Assert.Equal(200001, r.MusicId);

        // tamper manifest with a path outside A002 -> must be ignored by remove
        var manifestPath = Path.Combine(sb.DataDir, "manifest.json");
        var raw = File.ReadAllText(manifestPath);
        var tampered = raw.Replace("\"files\": [", "\"files\": [\"A000\\\\music\\\\music000008\\\\keep.txt\",");
        Assert.NotEqual(raw, tampered, "manifest format assumption");
        File.WriteAllText(manifestPath, tampered, new UTF8Encoding(false));
        sb.Mgr.RemoveCustom(200001);
        Assert.FileExists(decoyFile, "files outside A002 must never be deleted");
        Assert.Equal("official data", File.ReadAllText(decoyFile));
    }

    // --- package audio: convert WAV -> ACB/AWB, link via cueName.id = alias, clean on remove ---
    private static byte[] MakeToneWav(int sampleRate = 44100, double seconds = 0.6)
    {
        var samples = (int)(sampleRate * seconds);
        var dataSize = samples * 2 * 2;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataSize);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);            // PCM
        w.Write((short)2);            // stereo
        w.Write(sampleRate);
        w.Write(sampleRate * 4);      // byte rate
        w.Write((short)4);            // block align
        w.Write((short)16);           // bits per sample
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataSize);
        for (var i = 0; i < samples; i++)
        {
            var v = (short)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * 8000);
            w.Write(v);
            w.Write(v);
        }
        w.Flush();
        return ms.ToArray();
    }

    public static void PackageAudio_IsTranscodedToAcbAwb_AndRemovedCleanly()
    {
        using var sb = NewSandbox();
        var token = sb.Mgr.Upload("audio_test.zip", ZipBytes(
            ("track.wav", MakeToneWav()),
            ("sample_04.ma2", Fixture("sample_04.ma2"))));
        var a = sb.Mgr.Analyze(token);
        Assert.True(a.HasAudio, "wav in the package should be detected as convertible audio");
        Assert.Equal("track.wav", a.AudioFile, "audio file name");

        var r = sb.Mgr.Commit(token, new ImportCommitOptions
        {
            Title = "包内音频测试", Artist = "Tester", Designer = "Tester", Bpm = 120,
            UsePackageAudio = true, AudioSourceId = null, Charts = OptionsFrom(a, 12.0),
        });
        Assert.Equal(200001, r.MusicId);
        Assert.True(r.UsePackageAudio, "result should flag package audio");
        Assert.Equal(0, r.AudioSourceId, "package audio must not reference an official song");
        Assert.True((r.AudioSourceTitle ?? "").Contains("track.wav"), "audio title should name the package file: " + r.AudioSourceTitle);

        var songDir = Path.Combine(sb.A002, "music", "music200001");
        var xml = XElement.Load(Path.Combine(songDir, "Music.xml"));
        Assert.Equal("1", X(xml, "cueName/id"), "cueName.id must point to alias 000001 for custom audio");
        Assert.Equal("包内音频测试", X(xml, "cueName/str"));
        var acb = Path.Combine(sb.A002, "SoundData", "music000001.acb");
        var awb = Path.Combine(sb.A002, "SoundData", "music000001.awb");
        Assert.FileExists(acb);
        Assert.FileExists(awb);
        Assert.True(new FileInfo(acb).Length > 100, "acb should contain data");
        Assert.True(new FileInfo(awb).Length > 1000, "awb should contain encoded audio");
        Assert.Equal("AFS2", Encoding.ASCII.GetString(File.ReadAllBytes(awb), 0, 4));

        var manifest = File.ReadAllText(Path.Combine(sb.DataDir, "manifest.json"));
        Assert.True(manifest.Contains("\"usePackageAudio\": true"), "manifest records package audio");
        var item = sb.Mgr.ListCustom().Single();
        Assert.True(item.UsePackageAudio, "list should flag package audio");
        Assert.True((item.AudioSourceTitle ?? "").Contains("track.wav"));

        sb.Mgr.RemoveCustom(200001);
        Assert.True(!File.Exists(acb), "acb should be removed");
        Assert.True(!File.Exists(awb), "awb should be removed");
        Assert.Equal(0, sb.Mgr.ListCustom().Count);
    }
}
