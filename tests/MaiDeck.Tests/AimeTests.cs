using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Tests;

/// <summary>
/// Aime card game-data feature: local DEVICE\aime.txt reading, Aqua Net card/export/statistic/
/// playlog endpoints (mock HTTP only), and the mapper that turns them into the page snapshot.
/// </summary>
public static class AimeTests
{
    private const string CardCode = "13600845513971684109";

    private const string CardsData = """
        [{"id":31030,"isMasterCard":true,"registerTime":"2026-11-26T21:17:21.965622","accessTime":"2026-12-17T23:02:46.153963","accessCodes":["13600845513971684109"]}]
        """;

    private const string PlayerInfoData = """
        {"playerId":3810,"iconId":1,"characterId":101,"playerRating":93,"highestRating":93,"userName":"Ｔｅｓｔ","title":"でびゅー","titleRarity":"Normal","courseRank":0,"classRank":0,"currentClassPoint":0,"classupPoint":30,"totalAwake":0,"playCount":2,"lastPlayDate":"2026-12-18 00:21:47.0","comment":"","cards":["13600845513971684109"]}
        """;

    private const string ExportData = """
        {"gameId":"SDEZ","extId":97195280,"userData":{"accessCode":"13600845513971684109","userName":"Ｔｅｓｔ","playerRating":93,"highestRating":93,"musicRating":93,"playCount":2,"lastPlayDate":"2026-12-18 00:21:47.0","firstPlayDate":"2026-11-28 01:03:09.0","lastGameId":"SDEZ","lastRomVersion":"1.71.00","lastDataVersion":"1.70.00","firstRomVersion":"1.66.00"},"userMusicDetailList":[{"musicId":11794,"level":1,"playCount":1,"achievement":85568,"comboStatus":0,"syncStatus":0,"deluxscoreMax":56,"scoreRank":0,"extNum1":0},{"musicId":11365,"level":3,"playCount":1,"achievement":514702,"comboStatus":0,"syncStatus":0,"deluxscoreMax":739,"scoreRank":1,"extNum1":0}]}
        """;

    private const string StatisticData = """
        {"total":6543,"rankSSSP":0,"rankSSS":0,"rankSSP":0,"rankSS":0,"rankSP":0,"rankS":0,"clear":6,"star5":0,"star4":0,"star3":0,"star2":0,"star1":0,"allPerfectPlus":0,"allPerfect":0,"fullComboPlus":0,"fullCombo":0,"fullSyncDxPlus":0,"fullSyncDx":0,"fullSyncPlus":0,"fullSync":0}
        """;

    private const string PlaylogDetailData = """
        {"content":[{"id":481129,"music":{"id":11365,"title":"アンビバレンス","artist":"すりぃ×相沢","imgUrl":"x.png","difficulty":"BASIC","level":""},"summary":{"mode":0,"playDate":"2026-12-18T00:18:17","track":3,"achievement":603282,"scoreRank":2,"dxScore":174,"maxDxScore":606,"matchingRank":0,"maxCombo":21,"totalCombo":202,"maxSync":21,"totalSync":0},"badge":{"comboStatus":0,"syncStatus":0,"isAchieveNewRecord":true,"isDeluxscoreNewRecord":true},"chart":{"fastCount":24,"lateCount":84,"detail":{"tapNote":{"criticalPerfect":9,"perfect":13,"great":37,"good":61,"miss":43},"holdNote":{"criticalPerfect":4,"perfect":1,"great":6,"good":3,"miss":0},"slideNote":{"criticalPerfect":5,"perfect":0,"great":0,"good":0,"miss":0},"touchNote":{"criticalPerfect":12,"perfect":6,"great":0,"good":0,"miss":0},"breakNote":{"criticalPerfect":0,"perfect":0,"great":1,"good":0,"miss":1}}},"userInfo":{"beforeDeluxRating":70,"afterDeluxRating":93,"beforeGrade":0,"afterGrade":0,"beforeRating":70,"afterRating":93}}],"page":0,"totalElements":1,"totalPages":1}
        """;

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string Envelope(string data) => "{\"code\":0,\"data\":" + data + ",\"message\":\"OK\"}";

    private sealed class MockHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public List<string> Urls { get; } = new();
        public List<(string Method, string Url, string? Auth)> Requests { get; } = new();
        public MockHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Urls)
            {
                var url = request.RequestUri?.ToString() ?? "";
                Urls.Add(url);
                Requests.Add((request.Method.Method, url, request.Headers.Authorization?.ToString()));
            }
            return Task.FromResult(_respond(request));
        }
    }

    private static HttpResponseMessage Json(int status, string json)
        => new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static MockHandler StandardMock() => new(req =>
    {
        var path = req.RequestUri!.AbsolutePath;
        return path switch
        {
            "/api/card/list" => Json(200, Envelope(CardsData)),
            "/api/game/mai2/playerInfo" => Json(200, Envelope(PlayerInfoData)),
            "/api/game/mai2/profile/export" => Json(200, Envelope(ExportData)),
            "/api/game/mai2/statistic" => Json(200, Envelope(StatisticData)),
            "/api/game/mai2/playlog/listDetail" => Json(200, Envelope(PlaylogDetailData)),
            _ => Json(404, "{\"code\":404,\"message\":\"not found\"}"),
        };
    });

    // ===================================================================== tests

    public static void CardFile_ReadsAndMasksLocalAimeCard()
    {
        var tmp = TestEnv.TempDir("maideck-aime-");
        try
        {
            var game = Path.Combine(tmp, "Game");
            var sa = Path.Combine(game, "Package", "Sinmai_Data", "StreamingAssets");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            Directory.CreateDirectory(Path.Combine(game, "Package", "DEVICE"));
            File.WriteAllText(Path.Combine(game, "Package", "DEVICE", "aime.txt"), CardCode + "\r\n");
            TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", sa, () =>
            {
                TestEnv.WithEnv("MAIDECK_DATA_DIR", Path.Combine(tmp, "data"), () =>
                {
                    var gp = GamePaths.Discover();
                    var read = AimeCardFile.Read(gp);
                    Assert.True(read.Found, "aime.txt should be found: " + read.Error);
                    Assert.Equal(CardCode, read.AccessCode);
                    Assert.Equal(Path.Combine(game, "Package", "DEVICE", "aime.txt"), read.FilePath);
                    Assert.Equal("1360 •••• •••• 4109", AimeCardFile.Mask(read.AccessCode));

                    var missing = AimeCardFile.Read(gp, Path.Combine(tmp, "nope.txt"));
                    Assert.False(missing.Found);
                    Assert.NotNull(missing.Error);

                    File.WriteAllText(Path.Combine(game, "Package", "DEVICE", "aime.txt"), "not a card code");
                    var bad = AimeCardFile.Read(gp);
                    Assert.False(bad.Found, "junk content must not be accepted");
                    Assert.Contains("没有有效的卡号", bad.Error ?? "");
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static async Task Endpoints_PathsAuthAndParsing()
    {
        var handler = StandardMock();
        var client = new AquaNetClient("https://mock.aqua.test", 15, handler);
        var cards = await client.GetCardsAsync("tok-1");
        Assert.Equal(1, cards.Count);
        Assert.Equal(31030L, cards[0].Id);
        Assert.True(cards[0].IsMasterCard);
        Assert.Equal(CardCode, cards[0].AccessCodes[0]);
        Assert.Contains("2026-11-26", cards[0].RegisterTime);

        var export = await client.GetProfileExportAsync("tok-1");
        Assert.True(export.TryGetProperty("userData", out var ud));
        Assert.Equal(CardCode, ud.GetProperty("accessCode").GetString());

        var stats = await client.GetStatisticsAsync("tok-1");
        Assert.Equal(6, stats.GetProperty("clear").GetInt32());

        var plays = await client.GetPlayLogDetailsAsync("tok-1");
        Assert.Equal(1, plays.GetProperty("content").GetArrayLength());
        Assert.True(handler.Urls.Any(u => u.Contains("/api/game/mai2/playlog/listDetail") && u.Contains("page=0") && u.Contains("size=20")), "listDetail query page/size");

        // 403 -> NOT_LOGGED_IN
        var denied = new AquaNetClient("https://mock.aqua.test", 15, new MockHandler(_ => Json(403, "{\"code\":403,\"message\":\"forbidden\"}")));
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => denied.GetProfileExportAsync("bad"));
        Assert.Equal("NOT_LOGGED_IN", ex.Code);
    }

    public static void Mapper_BuildsSnapshotAndMapsCatalog()
    {
        var cards = new List<AimeCardDto>
        {
            new() { Id = 31030, IsMasterCard = true, RegisterTime = "2026-11-26T21:17:21.965622", AccessTime = "2026-12-17T23:02:46.153963", AccessCodes = new() { CardCode } },
        };
        var catalog = new Catalog(TestEnv.RealStreamingAssets());
        var read = new AimeCardReadResult { AccessCode = CardCode, FilePath = @"X:\Game\Package\DEVICE\aime.txt" };
        var snap = AimeDataMapper.Build(cards, read, Parse(PlayerInfoData), Parse(ExportData), Parse(StatisticData), Parse(PlaylogDetailData), catalog, DateTimeOffset.Parse("2026-12-19T10:00:00+08:00"));

        Assert.NotNull(snap.LocalCard);
        Assert.Equal(31030L, snap.LocalCard!.Id);
        Assert.Equal(31030L, snap.DisplayCard!.Id);
        Assert.Equal(0, snap.Warnings.Count, "no warnings expected: " + string.Join(" | ", snap.Warnings));
        Assert.Equal("Ｔｅｓｔ", snap.Profile.UserName);
        Assert.Equal("でびゅー", snap.Profile.Title);
        Assert.Equal(93, snap.Profile.PlayerRating);
        Assert.Equal(93, snap.Profile.HighestRating);
        Assert.Equal(2, snap.Profile.PlayCount);
        Assert.Equal(3810, snap.Profile.PlayerId);
        Assert.Equal("SDEZ", snap.Profile.GameId);
        Assert.Contains("2026-11-28", snap.Profile.FirstPlayDate);
        Assert.Equal(6, snap.Stats.Clear);

        Assert.Equal(1, snap.RecentPlays.Count);
        var p = snap.RecentPlays[0];
        Assert.Equal(11365, p.MusicId);
        Assert.Equal("アンビバレンス", p.Title);
        Assert.Equal("BASIC", p.Difficulty);
        Assert.Equal(0, p.DifficultyIndex);
        Assert.True(p.Constant is > 0, "constant mapped from local catalog");
        Assert.Equal("B", p.RankLabel);
        Assert.True(Math.Abs(p.Achievement - 60.3282) < 1e-6);
        Assert.Equal(174, p.DxScore);
        Assert.Equal(606, p.MaxDxScore);
        Assert.Equal(21, p.MaxCombo);
        Assert.Equal(202, p.TotalCombo);
        Assert.Equal(30, p.CriticalPerfect);
        Assert.Equal(20, p.Perfect);
        Assert.Equal(44, p.Great);
        Assert.Equal(64, p.Good);
        Assert.Equal(44, p.Miss);
        Assert.Equal(24, p.FastCount);
        Assert.Equal(84, p.LateCount);
        Assert.Equal(70, p.BeforeRating);
        Assert.Equal(93, p.AfterRating);
        Assert.Equal(3, p.Track);
        Assert.Equal("2026-12-18 00:18", p.PlayDate);
        Assert.True(p.IsNewRecord);

        Assert.Equal(2, snap.Scores.Count);
        var first = snap.Scores[0];
        Assert.Equal(11365, first.MusicId);
        Assert.Equal("アンビバレンス", first.Title);
        Assert.Equal(3, first.DifficultyIndex);
        Assert.Equal("MASTER", first.Difficulty);
        Assert.Equal("C", first.RankLabel); // scoreRank 1 = C
        Assert.True(Math.Abs(first.Achievement - 51.4702) < 1e-6);
        var second = snap.Scores[1];
        Assert.Equal(11794, second.MusicId);
        Assert.Equal("オーバーライド", second.Title);
        Assert.Equal("ADVANCED", second.Difficulty);
        Assert.Equal("D", second.RankLabel);
        Assert.True(!string.IsNullOrWhiteSpace(second.LevelText), "level text mapped from catalog");
    }

    public static void Mapper_HandlesMissingLocalCard()
    {
        var cards = new List<AimeCardDto> { new() { Id = 8, IsMasterCard = false, AccessCodes = new() { "11111111111111111111" } } };
        var read = new AimeCardReadResult { AccessCode = CardCode, Error = null };
        var snap = AimeDataMapper.Build(cards, read, Parse(PlayerInfoData), Parse("{\"userData\":{}}"), null, null, null, DateTimeOffset.Now);
        Assert.Null(snap.LocalCard);
        Assert.Equal(8L, snap.DisplayCard!.Id);
        Assert.True(snap.Warnings.Any(w => w.Contains("不在当前 Aqua Net 账号的卡片列表")), "warning about unmatched local card");
        Assert.True(snap.Warnings.Any(w => w.Contains("曲库")), "warning about missing catalog");
        Assert.Equal("D", AimeDataMapper.RankLabel(0));
        Assert.Equal("—", AimeDataMapper.RankLabel(99));
        Assert.Equal(4, AimeDataMapper.DifficultyIndex("Re:MASTER"));
        Assert.Equal(3, AimeDataMapper.DifficultyIndex("MASTER"));
    }

    public static void DataService_LoadsAndMatchesLocalCard()
    {
        var tmp = TestEnv.TempDir("maideck-aime-");
        try
        {
            var game = Path.Combine(tmp, "Game");
            var sa = Path.Combine(game, "Package", "Sinmai_Data", "StreamingAssets");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            Directory.CreateDirectory(Path.Combine(game, "Package", "DEVICE"));
            File.WriteAllText(Path.Combine(game, "Package", "DEVICE", "aime.txt"), CardCode);
            TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", sa, () =>
            {
                TestEnv.WithEnv("MAIDECK_DATA_DIR", Path.Combine(tmp, "data"), () =>
                {
                    var gp = GamePaths.Discover();
                    var client = new AquaNetClient("https://mock.aqua.test", 15, StandardMock());
                    var catalog = new Catalog(TestEnv.RealStreamingAssets());
                    var snap = AimeDataService.LoadAsync(client, "tok", gp, catalog).GetAwaiter().GetResult();
                    Assert.Equal(CardCode, snap.LocalCode);
                    Assert.NotNull(snap.LocalCard);
                    Assert.Equal(31030L, snap.LocalCard!.Id);
                    Assert.Equal(1, snap.RecentPlays.Count);
                    Assert.Equal(2, snap.Scores.Count);
                    Assert.Equal(6, snap.Stats.Clear);
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static void CardFile_ReadsFelicaAndMatchesCaseInsensitive()
    {
        var tmp = TestEnv.TempDir("maideck-aime-");
        try
        {
            var game = Path.Combine(tmp, "Game");
            var sa = Path.Combine(game, "Package", "Sinmai_Data", "StreamingAssets");
            Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
            Directory.CreateDirectory(Path.Combine(game, "Package", "DEVICE"));
            // no aime.txt; only a 16-char FeliCa IDm (hex letters) in felica.txt
            File.WriteAllText(Path.Combine(game, "Package", "DEVICE", "felica.txt"), "0123456789abcdef\n");
            TestEnv.WithEnv("MAIDECK_STREAMING_ASSETS", sa, () =>
            {
                TestEnv.WithEnv("MAIDECK_DATA_DIR", Path.Combine(tmp, "data"), () =>
                {
                    var gp = GamePaths.Discover();
                    var read = AimeCardFile.Read(gp);
                    Assert.True(read.Found, "felica.txt should be read: " + read.Error);
                    Assert.Equal("0123456789abcdef", read.AccessCode);
                    Assert.Equal("felica.txt", read.Source);
                    Assert.Contains("FeliCa", read.CardKind ?? "");
                    Assert.Equal("0123 ••• •••• CDEF", AimeCardFile.Mask(read.AccessCode));
                    Assert.True(AimeCardFile.Matches("0123456789abcdef", "0123456789ABCDEF"), "card numbers compare case-insensitively");
                    Assert.False(AimeCardFile.Matches("0123456789abcdef", "0123456789abcdee"));
                    Assert.True(AimeCardFile.IsValidCode("13600845513971684109", out var norm));
                    Assert.Equal("13600845513971684109", norm);
                    Assert.False(AimeCardFile.IsValidCode("abc", out _), "too short");
                    Assert.False(AimeCardFile.IsValidCode("123456789012345678901", out _), "21 chars");
                });
            });
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    public static void PcscCodec_DecodesCardIdsAndAtr()
    {
        var block = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        Assert.Equal("060708090A0B0C0D0E0F", AimePcscReader.DecodeMifareBlock(block));
        Assert.Null(AimePcscReader.DecodeMifareBlock(new byte[10]));
        Assert.Equal("0102030405060708", AimePcscReader.DecodeFelicaUid(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        Assert.Null(AimePcscReader.DecodeFelicaUid(new byte[] { 1, 2, 3, 4 }));

        var m1kAtr = new byte[] { 0x3B, 0x8F, 0x80, 0x01, 0x80, 0x4F, 0x0C, 0xA0, 0x00, 0x00, 0x03, 0x06, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x6A };
        var felicaAtr = new byte[] { 0x3B, 0x8F, 0x80, 0x01, 0x80, 0x4F, 0x0C, 0xA0, 0x00, 0x00, 0x03, 0x06, 0x11, 0x00, 0x3B, 0x00, 0x00, 0x00, 0x00, 0x6A };
        Assert.Equal("Mifare", AimePcscReader.AtrHint(m1kAtr));
        Assert.Equal("FeliCa", AimePcscReader.AtrHint(felicaAtr));
        Assert.Null(AimePcscReader.AtrHint(new byte[] { 0x3B, 0x00 }));
    }

    public static async Task CardActions_PostQueryAndErrors()
    {
        var handler = new MockHandler(_ => Json(200, "{\"code\":0,\"data\":null,\"message\":\"OK\"}"));
        var client = new AquaNetClient("https://mock.aqua.test", 15, handler);
        await client.SetMasterCardAsync("tok-a", 31030);
        await client.BindCardAsync("tok-b", "13600845513971684109");
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("POST", handler.Requests[0].Method);
        Assert.Contains("/api/card/set", handler.Requests[0].Url);
        Assert.Contains("cardId=31030", handler.Requests[0].Url);
        Assert.Equal("Bearer tok-a", handler.Requests[0].Auth);
        Assert.Equal("POST", handler.Requests[1].Method);
        Assert.Contains("/api/card/bind", handler.Requests[1].Url);
        Assert.Contains("accessCode=13600845513971684109", handler.Requests[1].Url);
        Assert.Equal("Bearer tok-b", handler.Requests[1].Auth);

        // business error message passes through
        var errClient = new AquaNetClient("https://mock.aqua.test", 15, new MockHandler(_ => Json(200, "{\"code\":500,\"message\":\"卡号已被其他账号绑定\",\"data\":null}")));
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => errClient.SetMasterCardAsync("tok", 1));
        Assert.Equal("AQUA_NET_ERROR", ex.Code);
        Assert.Contains("卡号已被其他账号绑定", ex.Message);

        // 403 -> login required
        var denied = new AquaNetClient("https://mock.aqua.test", 15, new MockHandler(_ => Json(403, "{\"code\":403,\"message\":\"forbidden\"}")));
        var ex2 = await Assert.ThrowsAsync<AquaNetException>(() => denied.BindCardAsync("tok", "13600845513971684109"));
        Assert.Equal("NOT_LOGGED_IN", ex2.Code);
    }

    public static void Mapper_MarksPhysicalCardSourceAndNormalizesCardId()
    {
        var cards = new List<AimeCardDto>
        {
            new() { Id = 40001, IsMasterCard = true, AccessCodes = new() { "0123456789abcdef" } },
        };
        var read = new AimeCardReadResult { AccessCode = "0123456789ABCDEF", Source = "reader", CardKind = "Mifare Classic 1K", ReaderName = "Test PCSC Reader" };
        var snap = AimeDataMapper.Build(cards, read, Parse(PlayerInfoData), Parse("{\"userData\":{}}"), null, null, null, DateTimeOffset.Now);
        Assert.Equal("reader", snap.LocalSource);
        Assert.Equal("Mifare Classic 1K", snap.LocalCardKind);
        Assert.Equal("Test PCSC Reader", snap.LocalReaderName);
        Assert.NotNull(snap.LocalCard);
        Assert.Equal(40001L, snap.LocalCard!.Id);
        Assert.Equal("0123 ••• •••• CDEF", AimeCardFile.Mask(snap.LocalCode));
    }
}
