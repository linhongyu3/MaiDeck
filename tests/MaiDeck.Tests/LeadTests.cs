using System.Text;
using MaiDeck.Services;

namespace MaiDeck.Tests;

internal static class TestEnv
{
    public static string WorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Package", "Sinmai_Data", "StreamingAssets")))
                return dir.FullName;
        }
        // fallback: MaiDeck's parent
        dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "web")) && Directory.Exists(Path.Combine(dir.FullName, "src")))
                return dir.Parent!.FullName;
        }
        throw new Exception("cannot locate workspace root");
    }

    public static string RealStreamingAssets() => Path.Combine(WorkspaceRoot(), "Package", "Sinmai_Data", "StreamingAssets");

    public static string TempDir(string prefix = "maideck-test-")
    {
        var p = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }

    public static void WithEnv(string name, string? value, Action action)
    {
        var old = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, value);
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, old);
        }
    }
}

public static class CatalogTests
{
    public static void LoadsJp171Catalog()
    {
        var cat = new Catalog(TestEnv.RealStreamingAssets());
        Assert.Equal(0, cat.Errors.Count, "catalog parse errors");
        Assert.Equal(1676, cat.Songs.Count, "unique official songs");
        Assert.Equal(27, cat.LatestVersion.Id, "latest AddVersion id");
        Assert.Equal("MAGiCAL", cat.LatestVersion.Name, "latest version name");
        Assert.Equal(24, cat.LatestVersion.SongCount, "songs in latest version");
        Assert.Equal(1675, cat.Songs.Values.Count(s => s.AudioAvailable), "songs with audio");
        Assert.False(cat.Songs.ContainsKey(200001));
    }

    public static void ParsesMusicXmlFields()
    {
        var cat = new Catalog(TestEnv.RealStreamingAssets());
        var s = cat.GetSong(12023)!;
        Assert.NotNull(s);
        Assert.Equal("Dear Player 2", s.Title);
        Assert.Equal("tn-shi", s.Artist);
        Assert.Equal(205.0, s.Bpm);
        Assert.Equal(2023, s.CueId, "cue id is not the music id");
        Assert.Equal("music002023", s.AudioKey);
        Assert.True(s.AudioAvailable);
        Assert.Equal(27, s.AddVersionId);
        Assert.Equal("MAGiCAL", s.AddVersionName);
        var m = s.GetChart(3)!;
        Assert.Equal("MASTER", m.Difficulty);
        Assert.Equal(14, m.Level);
        Assert.Equal(0, m.LevelDecimal);
        Assert.Equal(14.0, m.Constant);
        Assert.Equal(21, m.MusicLevelId);
        Assert.Equal(979, m.MaxNotes);
        Assert.True(m.Enabled);
        Assert.False(s.GetChart(0)!.Enabled);
        Assert.Equal("012023_03.ma2", m.Path);
    }

    public static void MusicLevelMappingFollowsJpTable()
    {
        var cat = new Catalog(TestEnv.RealStreamingAssets());
        Assert.Equal(21, cat.MusicLevelId(14, 0));
        Assert.Equal(22, cat.MusicLevelId(14, 7));
        Assert.Equal(20, cat.MusicLevelId(13, 7));
        Assert.Equal(19, cat.MusicLevelId(13, 0));
        Assert.Equal(9, cat.MusicLevelId(8, 5));
        Assert.Equal(10, cat.MusicLevelId(8, 6));
        Assert.Equal(18, cat.MusicLevelId(12, 7));
        Assert.Equal("14", cat.LevelNumFor(14, 0));
        Assert.Equal("14+", cat.LevelNumFor(14, 7));
        Assert.Equal("8", cat.LevelNumFor(8, 5));
        Assert.Equal("8+", cat.LevelNumFor(8, 6));
        Assert.Equal(22, cat.MusicLevelId(14, 9), "14.9 -> 14+ slot (value 146)");
        Assert.Equal(24, cat.MusicLevelId(15, 6));
    }

    public static void SearchFindsSongsByTitleArtistAndId()
    {
        var cat = new Catalog(TestEnv.RealStreamingAssets());
        var (items, total) = cat.Search("Dear Player", 30);
        Assert.True(total >= 1);
        Assert.Equal(12023, items[0].Id);
        var (byId, _) = cat.Search("12023", 30);
        Assert.Equal(12023, byId[0].Id);
        var (byArtist, _) = cat.Search("tn-shi", 30);
        Assert.True(byArtist.Any(s => s.Id == 12023));
        var (all, allTotal) = cat.Search("", 30);
        Assert.Equal(30, all.Count);
        Assert.Equal(1676, allTotal);
        Assert.True(all[0].AddVersionId >= all[^1].AddVersionId);
        var (none, noneTotal) = cat.Search("zzzz-no-such-song-zzzz", 30);
        Assert.Equal(0, none.Count);
        Assert.Equal(0, noneTotal);
        var (clamped, _) = cat.Search("a", 99999);
        Assert.True(clamped.Count <= 100, "limit is clamped to 100");
    }

    public static void CatalogExcludesCustomDirButCanIncludeIt()
    {
        var tmp = TestEnv.TempDir();
        try
        {
            var sa = Path.Combine(tmp, "SA");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            Directory.CreateDirectory(Path.Combine(sa, "A002", "music"));
            var official = File.ReadAllText(Path.Combine(TestEnv.RealStreamingAssets(), "A001", "music", "music012023", "Music.xml"));
            var custom = official.Replace("<id>12023</id>", "<id>200001</id>").Replace("Dear Player 2", "My Custom Song");
            File.WriteAllText(Path.Combine(sa, "A002", "music", "Music.xml"), custom);
            var catDefault = new Catalog(sa);
            Assert.Equal(0, catDefault.Songs.Count, "A002 excluded by default");
            var catInc = new Catalog(sa, includeCustom: true);
            Assert.Equal(1, catInc.Songs.Count);
            Assert.Equal("My Custom Song", catInc.GetSong(200001)!.Title);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}

public static class JacketTests
{
    public static void ParseAndUrlFormatting()
    {
        Assert.True(JacketService.TryParseId("012023", out var n1));
        Assert.Equal(12023, n1);
        Assert.True(JacketService.TryParseId("ui_jacket_012023.png", out var n2));
        Assert.Equal(12023, n2);
        Assert.True(JacketService.TryParseId("200001", out var n3));
        Assert.Equal(200001, n3);
        Assert.False(JacketService.TryParseId("abc", out _));
        Assert.Equal("/api/jacket/012023", JacketService.UrlFor(12023));
        Assert.Equal("/api/jacket/200001", JacketService.UrlFor(200001));
    }

    public static async Task ServesCachedOfficialJacket()
    {
        var paths = GamePaths.Discover();
        Assert.NotNull(paths.StreamingAssets);
        var jackets = new JacketService(paths);
        var (bytes, ctype) = await jackets.GetAsync(8, allowRemote: false);
        Assert.True(bytes.Length > 1000, "jacket bytes expected");
        Assert.Equal("image/jpeg", ctype);
        Assert.True(bytes[0] == 0xFF && bytes[1] == 0xD8, "JPEG magic");
        // unknown id falls back to the default cover, never throws
        var (fallback, _) = await jackets.GetAsync(999999, allowRemote: false);
        Assert.True(fallback.Length > 1000, "fallback cover expected");
    }

    public static async Task DxSongsResolveTheirMod10000JacketAlias()
    {
        // The game's built-in jacket cache (and its .ab cover assets) is keyed by musicId % 10000:
        // MAGiCAL song 11365 (アンビバレンス) is ui_jacket_001365.ab, Dear Player 2 (12023) is
        // ui_jacket_002023.ab. Those aliases do not collide with any base song, so DX songs must
        // resolve their own covers (not fall back to the default icon).
        var paths = GamePaths.Discover();
        var jackets = new JacketService(paths);
        var (b1, c1) = await jackets.GetAsync(12023, allowRemote: false);
        Assert.Equal("image/jpeg", c1, "Dear Player 2 (12023) should resolve ui_jacket_002023.jpg");
        Assert.True(b1.Length > 1000 && b1[0] == 0xFF && b1[1] == 0xD8, "002023 should be a JPEG cover");

        var (b2, c2) = await jackets.GetAsync(11365, allowRemote: false);
        Assert.Equal("image/jpeg", c2, "アンビバレンス (11365) should resolve ui_jacket_001365.jpg");
        Assert.True(b2.Length > 1000 && b2[0] == 0xFF && b2[1] == 0xD8, "001365 should be a JPEG cover");

        // a real old song still resolves its own cached jacket
        var (b3, c3) = await jackets.GetAsync(22, allowRemote: false);
        Assert.Equal("image/jpeg", c3);
        Assert.True(b3[0] == 0xFF && b3[1] == 0xD8);
    }

    public static void FindsCustomJacketByMod10000Alias()
    {
        var tmp = TestEnv.TempDir();
        try
        {
            var sa = Path.Combine(tmp, "SA");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            var la = Path.Combine(sa, "A002", "LocalAssets");
            Directory.CreateDirectory(la);
            var aliasFile = Path.Combine(la, "000001.png");
            File.WriteAllBytes(aliasFile, Enumerable.Repeat((byte)0x89, 512).ToArray());
            TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", sa, () =>
            {
                TestEnv.WithEnv("MAIDECK_DATA_DIR", Path.Combine(tmp, "data"), () =>
                {
                    var gp = GamePaths.Discover();
                    Assert.Equal(Path.GetFullPath(sa), gp.StreamingAssets);
                    var js = new JacketService(gp);
                    var (bytes, ctype) = js.GetAsync(200001, allowRemote: false).GetAwaiter().GetResult();
                    Assert.Equal(512, bytes.Length, "alias jacket should win over default cover");
                    Assert.Equal("image/png", ctype);
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}

public static class GamePathSettingsTests
{
    public static void ResolvesAllCommonGamePathShapes()
    {
        var ws = TestEnv.WorkspaceRoot();
        var pkg = Path.Combine(ws, "Package");
        var sa = TestEnv.RealStreamingAssets();

        foreach (var input in new[]
                 {
                     sa,                                                   // ...\StreamingAssets
                     pkg,                                                  // ...\Package
                     Path.Combine(pkg, "Sinmai_Data"),                     // ...\Sinmai_Data
                     Path.Combine(pkg, "Sinmai.exe"),                      // exe file
                     ws,                                                   // workspace root (contains Package)
                     ws.TrimEnd('\\') + "\\",                              // trailing slash
                     "\"" + pkg + "\"",                                    // quoted (copy from Explorer)
                     Path.Combine(ws, "Package", "Sinmai_Data", "StreamingAssets", "A000"), // some subfolder? not supported -> skip below
                 })
        {
            if (input.EndsWith("A000")) continue;
            Assert.True(GamePaths.TryResolveGamePathInput(input, out var resolved, out var err), $"should resolve {input}: {err}");
            Assert.Equal(Path.GetFullPath(sa), resolved, $"input={input}");
        }
    }

    public static void RejectsInvalidGamePathInputs()
    {
        Assert.False(GamePaths.TryResolveGamePathInput("", out _, out var e1));
        Assert.True(e1.Length > 0);
        Assert.False(GamePaths.TryResolveGamePathInput("   ", out _, out _));
        Assert.False(GamePaths.TryResolveGamePathInput(Path.Combine(Path.GetTempPath(), "no-such-maideck-dir-" + Guid.NewGuid().ToString("N")), out _, out var e2));
        Assert.Contains("不存在", e2);
        // an existing folder without any game data
        var empty = TestEnv.TempDir();
        try
        {
            Assert.False(GamePaths.TryResolveGamePathInput(empty, out _, out var e3));
            Assert.Contains("未在该路径下找到", e3);
        }
        finally
        {
            try { Directory.Delete(empty, true); } catch { }
        }
    }

    public static void CustomGamePathPersistsInConfigAndCanBeCleared()
    {
        var tmp = TestEnv.TempDir();
        try
        {
            // Fake game data: a valid StreamingAssets with a single tiny A000/music folder.
            var fakeGame = Path.Combine(tmp, "somewhere", "MyMaimai");
            var fakeSa = Path.Combine(fakeGame, "Package", "Sinmai_Data", "StreamingAssets");
            Directory.CreateDirectory(Path.Combine(fakeSa, "A000", "music"));
            var dataDir = Path.Combine(tmp, "data");
            TestEnv.WithEnv("MAIDECK_DATA_DIR", dataDir, () =>
            {
                TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", null, () =>
                {
                    var gp = GamePaths.Discover();
                    // auto-detect from the test binary finds the real workspace game (not custom)
                    Assert.NotNull(gp.StreamingAssets);
                    Assert.False(gp.IsCustomPath);
                    Assert.False(File.Exists(gp.ConfigPath));

                    // save a custom path (using the parent folder of the fake simulator as user input)
                    gp.SaveCustomGamePath(fakeSa);
                    Assert.True(gp.IsCustomPath);
                    Assert.Equal("config", gp.AppliedFrom);
                    Assert.Equal(Path.GetFullPath(fakeSa), gp.StreamingAssets);
                    Assert.FileExists(gp.ConfigPath);
                    Assert.Contains("streamingAssets", File.ReadAllText(gp.ConfigPath));

                    // a fresh discovery uses the saved custom path, even though auto-detect would find the real one
                    var gp2 = GamePaths.Discover();
                    Assert.True(gp2.IsCustomPath);
                    Assert.Equal(Path.GetFullPath(fakeSa), gp2.StreamingAssets);

                    // clearing falls back to auto detection (real workspace game)
                    gp2.ClearCustomGamePath();
                    Assert.False(gp2.IsCustomPath);
                    Assert.Equal(Path.GetFullPath(TestEnv.RealStreamingAssets()), gp2.StreamingAssets);
                    Assert.DoesNotContain("streamingAssets", File.ReadAllText(gp2.ConfigPath));
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static void DefaultDirs_AccountInAppData_ProgramDataInAppFolder()
    {
        var def = GamePaths.DefaultDataDir();
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MaiDeck");
        Assert.Equal(expected, def);
        Assert.Contains("AppData", def);
        Assert.True(def.EndsWith("MaiDeck", StringComparison.Ordinal));
        // Program data lives inside the app folder; only account data (session.json) stays in AppData.
        var oldData = Environment.GetEnvironmentVariable("MAIDECK_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("MAIDECK_DATA_DIR", null);
            var prog = GamePaths.DefaultProgramDataDir(@"C:\Apps\MaiDeck\app");
            Assert.Equal(Path.Combine(@"C:\Apps\MaiDeck\app", "data"), prog);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAIDECK_DATA_DIR", oldData);
        }
    }

    public static void ProgramDataIsInsideAppFolder_OnlySessionInAppData()
    {
        var oldData = Environment.GetEnvironmentVariable("MAIDECK_DATA_DIR");
        var oldAcc = Environment.GetEnvironmentVariable("MAIDECK_ACCOUNT_DIR");
        var oldSa = Environment.GetEnvironmentVariable("MAIDECK_STREAMING_ASSETS");
        try
        {
            Environment.SetEnvironmentVariable("MAIDECK_DATA_DIR", null);
            Environment.SetEnvironmentVariable("MAIDECK_ACCOUNT_DIR", null);
            Environment.SetEnvironmentVariable("MAIDECK_STREAMING_ASSETS", null);
            var gp = GamePaths.Discover();
            Assert.Equal(Path.Combine(gp.AppRoot, "data"), gp.DataDir, "program data must live in <AppRoot>\\data");
            Assert.Equal(GamePaths.DefaultDataDir(), gp.AccountDir, "account dir must be %APPDATA%\\MaiDeck");
            Assert.True(gp.ConfigPath.StartsWith(gp.DataDir, StringComparison.OrdinalIgnoreCase), "config.json inside program data");
            Assert.True(gp.ManifestPath.StartsWith(gp.DataDir, StringComparison.OrdinalIgnoreCase), "manifest.json inside program data");
            Assert.True(gp.StagingDir.StartsWith(gp.DataDir, StringComparison.OrdinalIgnoreCase), "staging inside program data");
            Assert.True(gp.SessionPath.StartsWith(gp.AccountDir, StringComparison.OrdinalIgnoreCase), "session.json in account dir");
            Assert.True(gp.SessionPath.EndsWith("session.json", StringComparison.OrdinalIgnoreCase));
            Assert.False(gp.DataDir.StartsWith(gp.AccountDir, StringComparison.OrdinalIgnoreCase), "program data must not live in AppData");
            Assert.False(gp.DataDir.StartsWith(@"C:\Users\", StringComparison.OrdinalIgnoreCase), "program data must not live under C:\\Users");
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAIDECK_DATA_DIR", oldData);
            Environment.SetEnvironmentVariable("MAIDECK_ACCOUNT_DIR", oldAcc);
            Environment.SetEnvironmentVariable("MAIDECK_STREAMING_ASSETS", oldSa);
        }
    }
}

public static class SessionTests
{
    public static void RememberPersistsTokenButNeverPassword()
    {
        var tmp = TestEnv.TempDir();
        try
        {
            var sa = Path.Combine(tmp, "SA");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            var dataDir = Path.Combine(tmp, "data");
            TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", sa, () =>
            {
                TestEnv.WithEnv("MAIDECK_DATA_DIR", dataDir, () =>
                {
                    var gp = GamePaths.Discover();
                    var store = new SessionStore(gp);
                    Assert.False(store.LoggedIn);
                    store.Set("tok-abc-123", "Tester", "tester@example.com", remember: true);
                    Assert.True(File.Exists(gp.SessionPath), "session file should exist");
                    var raw = File.ReadAllText(gp.SessionPath, Encoding.UTF8);
                    Assert.Contains("tok-abc-123", raw);
                    Assert.DoesNotContain("password", raw, "must not store password");
                    var store2 = new SessionStore(gp);
                    Assert.True(store2.LoggedIn, "reload restores session");
                    Assert.Equal("tok-abc-123", store2.Token);
                    Assert.Equal("Tester", store2.UserName);
                    Assert.True(store2.Remember);
                    store2.Clear();
                    Assert.False(File.Exists(gp.SessionPath), "clear removes persisted file");
                    var store3 = new SessionStore(gp);
                    Assert.False(store3.LoggedIn);
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static void WithoutRememberTokenIsMemoryOnly()
    {
        var tmp = TestEnv.TempDir();
        try
        {
            var sa = Path.Combine(tmp, "SA");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            var dataDir = Path.Combine(tmp, "data");
            TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", sa, () =>
            {
                TestEnv.WithEnv("MAIDECK_DATA_DIR", dataDir, () =>
                {
                    var gp = GamePaths.Discover();
                    var store = new SessionStore(gp);
                    store.Set("tok-temp", "Tester", "t@example.com", remember: false);
                    Assert.True(store.LoggedIn);
                    Assert.False(File.Exists(gp.SessionPath), "must not persist without remember");
                    var store2 = new SessionStore(gp);
                    Assert.False(store2.LoggedIn);
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static void GamePathsAutoDiscoversJpPackage()
    {
        // Discover from the test binary location should find the workspace's Package.
        var oldEnv = Environment.GetEnvironmentVariable("MAIDECK_STREAMING_ASSETS");
        var oldData = Environment.GetEnvironmentVariable("MAIDECK_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("MAIDECK_STREAMING_ASSETS", null);
            Environment.SetEnvironmentVariable("MAIDECK_DATA_DIR", Path.Combine(Path.GetTempPath(), "maideck-test-data-" + Guid.NewGuid().ToString("N")));
            var gp = GamePaths.Discover();
            Assert.NotNull(gp.StreamingAssets, "auto discovery should find StreamingAssets; got: " + gp.GameError);
            Assert.True(File.Exists(Path.Combine(gp.StreamingAssets!, "A000", "music", "MusicSort.xml")), "A000 music data");
            Assert.NotNull(gp.PackageDir);
            Assert.True(File.Exists(Path.Combine(gp.AssetsDir, "default_cover.png")), "build-time assets should exist next to the source tree");
            Assert.True(File.Exists(Path.Combine(gp.AssetsDir, "jackets.zip")), "jacket archive should exist");
            Assert.True(File.Exists(Path.Combine(gp.AppRoot, "vendor", "MuConvert", "MuConvert.exe")), "vendor converter");
            // env override for data dir is in effect in this test (both data & account go to the temp dir)
            Assert.Equal(Path.GetFullPath(Environment.GetEnvironmentVariable("MAIDECK_DATA_DIR")!), gp.DataDir);
            Assert.Equal(gp.DataDir, gp.AccountDir);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAIDECK_STREAMING_ASSETS", oldEnv);
            Environment.SetEnvironmentVariable("MAIDECK_DATA_DIR", oldData);
        }
    }
}
