using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace MaiDeck.Services;

public sealed class ImportMusicXmlChart
{
    public int DifficultyIndex { get; set; }
    public int Level { get; set; }
    public int LevelDecimal { get; set; }
    public int MusicLevelId { get; set; }
    public int MaxNotes { get; set; }
    public int NotesType { get; set; }
    public string Designer { get; set; } = "";
}

public sealed class ImportMusicXmlInput
{
    public int MusicId { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string SortName { get; set; } = "";
    public double Bpm { get; set; } = 120;
    public int GenreId { get; set; } = 105;
    public string GenreName { get; set; } = "maimai";
    public int CueId { get; set; }
    public string CueName { get; set; } = "";
    public List<ImportMusicXmlChart> Charts { get; set; } = new();
}

/// <summary>
/// Builds the Music.xml for a self-made song in the 1.70/1.71 format.
/// <para>Field choices (verified against the decompiled game and official unlocked songs):</para>
/// <list type="bullet">
/// <item>lockType=0, eventName id=1 ("無期限常時解放") — EventManager hard-codes event 1 as always open and
/// NotesListManager hides songs whose eventName is not open, so id=0 would make the song invisible.</item>
/// <item>eventName2 id=0 ("解放なし").</item>
/// <item>Re:MASTER: subLockType=0 + subEventName id=1 when index 4 is enabled, otherwise subLockType=1 +
/// subEventName id=0 (NotesListManager disables slot 4 when subLockType != 0 or the sub event is closed).</item>
/// <item>movieName id=0 / empty str: MovieController falls back to A000/MovieData/dummy.dat.</item>
/// <item>cueName.id is the *audio source song's cue id*, not the new music id (SoundManager reads
/// SoundData/music{cue:06}.awb).</item>
/// <item>AddVersion 27 / MAGiCAL, version 27000.</item>
/// <item>bpm is an int in MusicData, so it is written as an integer.</item>
/// </list>
/// </summary>
public static class ImportMusicXmlBuilder
{
    private const string AlwaysOpenText = "無期限常時解放";
    private const string NoReleaseText = "解放なし";

    private static XElement El(string name, string value) => new(name, value);

    private static XElement StringId(string name, int id, string str) =>
        new(name, new XElement("id", id.ToString(CultureInfo.InvariantCulture)), new XElement("str", str ?? ""));

    private static string Fmt(int v) => v.ToString(CultureInfo.InvariantCulture);

    public static string Build(ImportMusicXmlInput input)
    {
        var id = input.MusicId;
        var charts = input.Charts.Where(c => c.DifficultyIndex is >= 0 and <= 4)
            .GroupBy(c => c.DifficultyIndex).Select(g => g.First()).ToDictionary(c => c.DifficultyIndex);
        var hasReMaster = charts.ContainsKey(4);

        var notesData = new XElement("notesData");
        for (var i = 0; i < 6; i++)
        {
            charts.TryGetValue(i, out var c);
            var enabled = c is not null;
            var path = enabled
                ? $"{id:000000}_{i:00}.ma2"
                : $"{id:000000}_{i:00}.ma2";
            notesData.Add(new XElement("Notes",
                new XElement("file", new XElement("path", path)),
                El("level", Fmt(enabled ? c!.Level : 0)),
                El("levelDecimal", Fmt(enabled ? c!.LevelDecimal : 0)),
                StringId("notesDesigner", enabled && !string.IsNullOrEmpty(c!.Designer) ? 999 : 0, enabled ? (c!.Designer ?? "") : ""),
                El("notesType", Fmt(enabled ? c!.NotesType : 0)),
                El("musicLevelID", Fmt(enabled ? c!.MusicLevelId : 0)),
                El("maxNotes", Fmt(enabled ? c!.MaxNotes : 0)),
                El("isEnable", enabled ? "true" : "false")));
        }

        var fixedOptions = new XElement("fixedOptions");
        for (var i = 0; i < 4; i++)
            fixedOptions.Add(new XElement("FixedOption", new XElement("_fixedOptionName"), new XElement("_fixedOptionValue")));

        var sortName = string.IsNullOrWhiteSpace(input.SortName) ? input.Title : input.SortName;

        var root = new XElement("MusicData",
            new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
            new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema"),
            El("dataName", $"music{id:000000}"),
            StringId("netOpenName", 260917, "Net260917"),
            StringId("releaseTagName", 7001, "Ver1.70.00"),
            El("disable", "false"),
            El("longMusic", "0"),
            StringId("name", id, input.Title),
            StringId("rightsInfoName", 0, ""),
            El("sortName", sortName),
            StringId("artistName", 0, input.Artist ?? ""),
            StringId("genreName", input.GenreId, input.GenreName ?? ""),
            El("bpm", Fmt((int)Math.Round(input.Bpm, MidpointRounding.AwayFromZero))),
            El("version", "27000"),
            StringId("AddVersion", 27, "MAGiCAL"),
            StringId("movieName", 0, ""),
            StringId("cueName", input.CueId, input.CueName ?? ""),
            El("dresscode", "false"),
            StringId("eventName", 1, AlwaysOpenText),
            StringId("eventName2", 0, NoReleaseText),
            StringId("subEventName", hasReMaster ? 1 : 0, hasReMaster ? AlwaysOpenText : NoReleaseText),
            El("lockType", "0"),
            El("subLockType", hasReMaster ? "0" : "1"),
            El("dotNetListView", "true"),
            notesData,
            El("utageKanjiName", ""),
            El("comment", ""),
            El("utagePlayStyle", "0"),
            fixedOptions,
            El("jacketFile", ""),
            El("thumbnailName", ""),
            El("rightFile", ""),
            El("priority", "0"));

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var sb = new StringBuilder();
        using (var writer = System.Xml.XmlWriter.Create(sb, new System.Xml.XmlWriterSettings
               {
                   Encoding = new UTF8Encoding(false),
                   Indent = true,
                   IndentChars = "  ",
                   NewLineChars = "\n",
                   OmitXmlDeclaration = false,
               }))
        {
            doc.Save(writer);
        }
        // XmlWriter over a StringBuilder always declares encoding="utf-16"; the file is written as UTF-8.
        return sb.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
    }
}
