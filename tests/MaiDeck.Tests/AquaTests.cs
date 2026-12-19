using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Tests;

/// <summary>
/// Tests for the Aqua Net client, B50 normaliser and demo generator.
/// Everything network-related uses an in-process <see cref="HttpMessageHandler"/>;
/// no real Aqua Net credentials or requests are ever used.
/// </summary>
public static class AquaTests
{
    private const string ApiBase = "https://mock.aqua.test";
    private const string IconBase = "https://static.msm.moe/mai2/icon/UI_Icon_";

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    // Loaded once for the whole test run (the real JP 1.71 catalog when available).
    private static readonly Lazy<Catalog?> RealCatalog = new(() =>
    {
        try
        {
            var sa = TestEnv.RealStreamingAssets();
            return Directory.Exists(sa) ? new Catalog(sa) : null;
        }
        catch
        {
            return null;
        }
    });

    private static readonly Lazy<Catalog> FakeCatalog = new(() => BuildFakeCatalog(
        (10, "FakeOld", 15, 13.8),
        (11, "FakeMid", 15, 13.4),
        (12, "FakeLatest", 20, 13.2)));

    // =====================================================================
    // HTTP mock infrastructure
    // =====================================================================
    private sealed class Call
    {
        public string Method = "";
        public string Url = "";
        public string? Authorization;
        public string? UserAgent;
        public string? ContentType;
        public string? Body;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;
        public List<Call> Calls { get; } = new();

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = (request, _) => Task.FromResult(respond(request));
        }

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = new Call
            {
                Method = request.Method.Method,
                Url = request.RequestUri?.ToString() ?? "",
                Authorization = request.Headers.Authorization?.ToString(),
                UserAgent = request.Headers.TryGetValues("User-Agent", out var ua) ? string.Join(" ", ua) : null,
                ContentType = request.Content?.Headers.ContentType?.ToString(),
                Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken),
            };
            Calls.Add(call);
            return await _respond(request, cancellationToken);
        }
    }

    private static HttpResponseMessage Json(int status, string json)
        => new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Html(int status, string text)
        => new((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "text/html") };

    private static StubHandler Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(respond);

    private static StubHandler StubJson(int status, string json) => new(_ => Json(status, json));

    private static AquaNetClient Client(StubHandler handler, int timeoutSeconds = 15)
        => new(ApiBase, timeoutSeconds, handler);

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    // =====================================================================
    // Login
    // =====================================================================

    public static async Task Login_Success_ParsesEnvelopeAndRequest()
    {
        var handler = StubJson(200,
            "{\"code\":0,\"data\":{\"token\":\"tok-123\",\"username\":\"プレイヤー\",\"roles\":[{\"id\":1}],\"permissions\":[\"READ\"]},\"message\":\"OK\"}");
        var client = new AquaNetClient(ApiBase + "/", 15, handler); // trailing slash tolerated
        var result = await client.LoginAsync("  a@b.c  ", "secret");

        Assert.Equal("tok-123", result.Token);
        Assert.Equal("プレイヤー", result.Username);
        Assert.Equal("プレイヤー", result.UserName, "UserName alias");
        Assert.Equal("a@b.c", result.Email);
        Assert.Equal(1, result.Roles.Count);
        Assert.Equal(1, result.Permissions.Count);

        Assert.Equal(1, handler.Calls.Count);
        var call = handler.Calls[0];
        Assert.Equal("POST", call.Method);
        Assert.Equal(ApiBase + "/api/prelogin/auth/email", call.Url, "trailing slash trimmed");
        Assert.Null(call.Authorization, "login must not send a bearer token");
        Assert.Equal("MaiDeck/1.0", call.UserAgent);
        Assert.Contains("application/json", call.ContentType ?? "");
        using var doc = JsonDocument.Parse(call.Body!);
        Assert.Equal("a@b.c", doc.RootElement.GetProperty("email").GetString(), "email trimmed");
        Assert.Equal("secret", doc.RootElement.GetProperty("password").GetString(), "password forwarded verbatim");
    }

    public static async Task Login_AcceptsMissingCodeAndBareShapes()
    {
        var a = await Client(StubJson(200, "{\"data\":{\"token\":\"t1\",\"username\":\"u1\"}}")).LoginAsync("a@b.c", "p");
        Assert.Equal("t1", a.Token);
        Assert.Equal("u1", a.Username);

        var b = await Client(StubJson(200, "{\"token\":\"t2\",\"userName\":\"u2\"}")).LoginAsync("a@b.c", "p");
        Assert.Equal("t2", b.Token);
        Assert.Equal("u2", b.Username);

        var c = await Client(StubJson(200, "{\"data\":\"t3\",\"userName\":\"u3\"}")).LoginAsync("a@b.c", "p");
        Assert.Equal("t3", c.Token);
        Assert.Equal("u3", c.Username);
    }

    public static async Task Login_Failure400_UsesServerMessage()
    {
        var handler = StubJson(400, "{\"code\":400,\"data\":null,\"message\":\"邮箱或密码错误，请检查后重试\"}");
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler).LoginAsync("a@b.c", "bad"));
        Assert.Equal("AUTH_FAILED", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("邮箱或密码错误", ex.Message);

        // HTML error pages must never be echoed to the user.
        var htmlEx = await Assert.ThrowsAsync<AquaNetException>(
            (Func<Task>)(() => Client(new StubHandler(_ => Html(400, "<html><body><h1>400 Bad Request</h1></body></html>")))
                .LoginAsync("a@b.c", "bad")));
        Assert.Equal("AUTH_FAILED", htmlEx.Code);
        Assert.Equal(401, htmlEx.HttpStatus);
        Assert.DoesNotContain("<html", htmlEx.Message);
        Assert.DoesNotContain("<h1", htmlEx.Message);
        Assert.True(htmlEx.Message.Length > 0);
    }

    public static async Task Login_Failure401And403_MapToAuthFailed()
    {
        var ex401 = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(401, "{\"message\":\"Bad credentials\"}")).LoginAsync("a@b.c", "wrong"));
        Assert.Equal("AUTH_FAILED", ex401.Code);
        Assert.Equal(401, ex401.HttpStatus);
        Assert.Contains("邮箱或密码错误", ex401.Message);
        Assert.DoesNotContain("Bad credentials", ex401.Message);

        // Spring Security's default 403 JSON must not leak "Forbidden" as the user message.
        var ex403 = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(403,
                    "{\"timestamp\":\"2026-12-18T10:00:00Z\",\"status\":403,\"error\":\"Forbidden\",\"path\":\"/api/prelogin/auth/email\"}"))
                .LoginAsync("a@b.c", "wrong"));
        Assert.Equal("AUTH_FAILED", ex403.Code);
        Assert.Equal(401, ex403.HttpStatus);
        Assert.DoesNotContain("Forbidden", ex403.Message);
        Assert.DoesNotContain("timestamp", ex403.Message);
        Assert.True(ex403.Message.Length > 0);
    }

    public static async Task Login_Failure_UnverifiedEmail_MessageMapped()
    {
        var ex = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(400, "{\"message\":\"Email not verified\"}")).LoginAsync("a@b.c", "p"));
        Assert.Equal("AUTH_FAILED", ex.Code);
        Assert.Contains("验证", ex.Message);
    }

    public static async Task Login_Failure_Http200EnvelopeCode()
    {
        var ex = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(200, "{\"code\":401,\"data\":null,\"message\":\"Invalid credentials\"}"))
                .LoginAsync("a@b.c", "wrong"));
        Assert.Equal("AUTH_FAILED", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("邮箱或密码错误", ex.Message);
    }

    public static async Task Login_BadResponses_ReturnBadResponse()
    {
        var cases = new (string Name, HttpResponseMessage Response)[]
        {
            ("html-200", Html(200, "<html>oops</html>")),
            ("empty-200", Json(200, "")),
            ("non-object-json", Json(200, "[1,2,3]")),
            ("missing-token", Json(200, "{\"code\":0,\"data\":{\"username\":\"u\"},\"message\":\"OK\"}")),
            ("null-data", Json(200, "{\"code\":0,\"data\":null}")),
        };
        foreach (var (name, response) in cases)
        {
            var ex = await Assert.ThrowsAsync<AquaNetException>(
                () => Client(new StubHandler(_ => response)).LoginAsync("a@b.c", "p"), name);
            Assert.Equal("BAD_RESPONSE", ex.Code, name);
            Assert.Equal(502, ex.HttpStatus, name);
            Assert.True(!string.IsNullOrWhiteSpace(ex.Message), name);
        }
    }

    public static async Task Login_EmptyCredentials_RejectedWithoutHttp()
    {
        var handler = StubJson(200, "{\"code\":0,\"data\":{\"token\":\"never\"}}");
        var client = Client(handler);
        var ex1 = await Assert.ThrowsAsync<AquaNetException>(() => client.LoginAsync("", "p"));
        Assert.Equal("AUTH_FAILED", ex1.Code);
        Assert.Equal(400, ex1.HttpStatus);
        var ex2 = await Assert.ThrowsAsync<AquaNetException>(() => client.LoginAsync("   ", "p"));
        Assert.Equal("AUTH_FAILED", ex2.Code);
        var ex3 = await Assert.ThrowsAsync<AquaNetException>(() => client.LoginAsync("a@b.c", ""));
        Assert.Equal("AUTH_FAILED", ex3.Code);
        Assert.Equal(0, handler.Calls.Count, "no HTTP request for empty credentials");
    }

    public static async Task Login_Server500_ReturnsAquaNetError()
    {
        var ex = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(500, "{\"timestamp\":\"x\",\"status\":500,\"error\":\"Internal Server Error\"}"))
                .LoginAsync("a@b.c", "p"));
        Assert.Equal("AQUA_NET_ERROR", ex.Code);
        Assert.Equal(502, ex.HttpStatus);
        Assert.Contains("HTTP 500", ex.Message);
    }

    public static async Task Login_NetworkError_MapsToAquaNetError()
    {
        var handler = new StubHandler((Func<HttpRequestMessage, HttpResponseMessage>)(_ => throw new HttpRequestException("Connection refused")));
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler).LoginAsync("a@b.c", "p"));
        Assert.Equal("AQUA_NET_ERROR", ex.Code);
        Assert.Equal(502, ex.HttpStatus);
        Assert.Contains("无法连接", ex.Message);

        var handler2 = new StubHandler((Func<HttpRequestMessage, HttpResponseMessage>)(_ => throw new IOException("socket closed")));
        var ex2 = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler2).LoginAsync("a@b.c", "p"));
        Assert.Equal("AQUA_NET_ERROR", ex2.Code);
        Assert.Equal(502, ex2.HttpStatus);
    }

    public static async Task Login_Timeout_MapsToAquaNetError()
    {
        var handler = new StubHandler(async (request, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Json(200, "{}");
        });
        var client = new AquaNetClient(ApiBase, 1, handler);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => client.LoginAsync("a@b.c", "p"));
        Assert.Equal("AQUA_NET_ERROR", ex.Code);
        Assert.Equal(502, ex.HttpStatus);
        Assert.Contains("超时", ex.Message);
        Assert.True(sw.ElapsedMilliseconds < 8000, $"timeout should fire around 1s (took {sw.ElapsedMilliseconds} ms)");
    }

    public static async Task Login_UsernameFallsBackToEmail()
    {
        var result = await Client(StubJson(200, "{\"code\":0,\"data\":{\"token\":\"tok\"}}")).LoginAsync("player@example.com", "p");
        Assert.Equal("tok", result.Token);
        Assert.Equal("player@example.com", result.Username);
    }

    // =====================================================================
    // playerInfo / rating / playlogs
    // =====================================================================

    public static async Task GetProfile_Success_ReturnsDataWithBearer()
    {
        var handler = StubJson(200,
            "{\"code\":0,\"data\":{\"userName\":\"Alice\",\"playerRating\":14321,\"highestRating\":14500,\"playCount\":1234,\"iconId\":1},\"message\":\"OK\"}");
        var profile = await Client(handler).GetProfileAsync("tok-abc");

        Assert.Equal(JsonValueKind.Object, profile.ValueKind);
        Assert.Equal("Alice", profile.GetProperty("userName").GetString());
        Assert.Equal(14321, profile.GetProperty("playerRating").GetInt32());
        Assert.Equal(1234, profile.GetProperty("playCount").GetInt32());

        Assert.Equal(1, handler.Calls.Count);
        var call = handler.Calls[0];
        Assert.Equal("GET", call.Method);
        Assert.Equal(ApiBase + "/api/game/mai2/playerInfo", call.Url);
        Assert.Equal("Bearer tok-abc", call.Authorization);
        Assert.Equal("MaiDeck/1.0", call.UserAgent);
        Assert.Null(call.Body);
    }

    public static async Task GetProfile_403_MapsToNotLoggedIn()
    {
        var handler = StubJson(403,
            "{\"timestamp\":\"2026-12-18T10:00:00.000+00:00\",\"status\":403,\"error\":\"Forbidden\",\"path\":\"/api/game/mai2/playerInfo\"}");
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler).GetProfileAsync("expired-token"));
        Assert.Equal("NOT_LOGGED_IN", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("登录已失效", ex.Message);
        Assert.DoesNotContain("Forbidden", ex.Message);
        Assert.DoesNotContain("timestamp", ex.Message);
    }

    public static async Task GetProfile_401_MapsToNotLoggedIn()
    {
        var ex = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(401, "{\"message\":\"Unauthorized\"}")).GetProfileAsync("bad-token"));
        Assert.Equal("NOT_LOGGED_IN", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("登录已失效", ex.Message);
    }

    public static async Task GetProfile_EnvelopeCode401_MapsToNotLoggedIn()
    {
        var ex = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(200, "{\"code\":401,\"data\":null,\"message\":\"token expired\"}")).GetProfileAsync("old-token"));
        Assert.Equal("NOT_LOGGED_IN", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("登录已失效", ex.Message);
    }

    public static async Task GetProfile_EmptyToken_RejectedWithoutHttp()
    {
        var handler = StubJson(200, "{\"code\":0,\"data\":{\"userName\":\"Never\"}}");
        var ex = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler).GetProfileAsync("   "));
        Assert.Equal("NOT_LOGGED_IN", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("请先登录", ex.Message);
        Assert.Equal(0, handler.Calls.Count);

        var exRating = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler).GetRatingAsync(""));
        Assert.Equal("NOT_LOGGED_IN", exRating.Code);
        Assert.Equal(0, handler.Calls.Count);
    }

    public static async Task GetProfile_BadResponses_ReturnBadResponse()
    {
        var cases = new (string Name, HttpResponseMessage Response)[]
        {
            ("html-200", Html(200, "<html>oops</html>")),
            ("empty-200", Json(200, "")),
            ("json-array", Json(200, "[1,2,3]")),
            ("missing-data", Json(200, "{\"code\":0,\"message\":\"OK\"}")),
            ("null-data", Json(200, "{\"code\":0,\"data\":null}")),
            ("empty-object", Json(200, "{\"code\":0,\"data\":{}}")),
            ("missing-fields", Json(200, "{\"code\":0,\"data\":{\"foo\":1}}")),
        };
        foreach (var (name, response) in cases)
        {
            var ex = await Assert.ThrowsAsync<AquaNetException>(
                () => Client(new StubHandler(_ => response)).GetProfileAsync("tok"), name);
            Assert.Equal("BAD_RESPONSE", ex.Code, name);
            Assert.Equal(502, ex.HttpStatus, name);
            Assert.True(!string.IsNullOrWhiteSpace(ex.Message), name);
        }
    }

    public static async Task GetProfile_BareAndNestedPayloads_Accepted()
    {
        var bare = await Client(StubJson(200, "{\"userName\":\"Bare\",\"playerRating\":10000}")).GetProfileAsync("tok");
        Assert.Equal("Bare", bare.GetProperty("userName").GetString());

        var nested = await Client(StubJson(200,
            "{\"code\":0,\"data\":{\"playerInfo\":{\"userName\":\"Nested\",\"playerRating\":12000}}}")).GetProfileAsync("tok");
        Assert.Equal("Nested", nested.GetProperty("userName").GetString());
    }

    public static async Task GetRating_Success_ReturnsDataWithLists()
    {
        var handler = StubJson(200,
            "{\"code\":0,\"data\":{\"rating\":14321,\"bestRatingList\":[{\"musicId\":12023,\"musicName\":\"Dear Player 2\",\"imgUrl\":\"x.png\",\"level\":3,\"ratingBase\":140,\"score\":1005000,\"rating\":315}],\"newRatingList\":[]},\"message\":\"OK\"}");
        var rating = await Client(handler).GetRatingAsync("tok-xyz");

        Assert.Equal(JsonValueKind.Object, rating.ValueKind);
        Assert.Equal(1, rating.GetProperty("bestRatingList").GetArrayLength());
        Assert.Equal(0, rating.GetProperty("newRatingList").GetArrayLength());
        Assert.Equal(12023, rating.GetProperty("bestRatingList")[0].GetProperty("musicId").GetInt32());

        var call = handler.Calls[0];
        Assert.Equal("GET", call.Method);
        Assert.Equal(ApiBase + "/api/game/mai2/rating", call.Url);
        Assert.Equal("Bearer tok-xyz", call.Authorization);
    }

    public static async Task GetRating_403_MapsToNotLoggedIn()
    {
        var ex = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(403, "{\"status\":403,\"error\":\"Forbidden\",\"path\":\"/api/game/mai2/rating\"}")).GetRatingAsync("tok"));
        Assert.Equal("NOT_LOGGED_IN", ex.Code);
        Assert.Equal(401, ex.HttpStatus);
        Assert.Contains("登录已失效", ex.Message);
    }

    public static async Task GetRating_BadResponses_ReturnBadResponse()
    {
        var cases = new (string Name, HttpResponseMessage Response)[]
        {
            ("non-json", Html(200, "<html>oops</html>")),
            ("missing-lists", Json(200, "{\"code\":0,\"data\":{\"rating\":1}}")),
            ("best-not-array", Json(200, "{\"code\":0,\"data\":{\"bestRatingList\":{},\"newRatingList\":[]}}")),
            ("new-not-array", Json(200, "{\"code\":0,\"data\":{\"bestRatingList\":[],\"newRatingList\":\"x\"}}")),
            ("data-null", Json(200, "{\"code\":0,\"data\":null}")),
        };
        foreach (var (name, response) in cases)
        {
            var ex = await Assert.ThrowsAsync<AquaNetException>(
                () => Client(new StubHandler(_ => response)).GetRatingAsync("tok"), name);
            Assert.Equal("BAD_RESPONSE", ex.Code, name);
            Assert.Equal(502, ex.HttpStatus, name);
            Assert.True(!string.IsNullOrWhiteSpace(ex.Message), name);
        }
    }

    public static async Task GetRating_ServerErrors_MapToAquaNetError()
    {
        var ex500 = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(500, "{\"error\":\"Internal Server Error\"}")).GetRatingAsync("tok"));
        Assert.Equal("AQUA_NET_ERROR", ex500.Code);
        Assert.Equal(502, ex500.HttpStatus);
        Assert.Contains("HTTP 500", ex500.Message);

        var ex429 = await Assert.ThrowsAsync<AquaNetException>(
            () => Client(StubJson(429, "{}")).GetRatingAsync("tok"));
        Assert.Equal("AQUA_NET_ERROR", ex429.Code);
        Assert.Equal(502, ex429.HttpStatus);

        var handler = new StubHandler((Func<HttpRequestMessage, HttpResponseMessage>)(_ => throw new HttpRequestException("Connection refused")));
        var exNet = await Assert.ThrowsAsync<AquaNetException>(() => Client(handler).GetRatingAsync("tok"));
        Assert.Equal("AQUA_NET_ERROR", exNet.Code);
        Assert.Equal(502, exNet.HttpStatus);
    }

    public static async Task GetPlayLogs_FailureReturnsNull_AndSuccessReturnsData()
    {
        var denied = await Client(StubJson(403, "{\"status\":403,\"error\":\"Forbidden\"}")).GetPlayLogsAsync("tok");
        Assert.Null(denied, "optional endpoint must not throw");

        var handler = StubJson(200, "{\"code\":0,\"data\":{\"content\":[{\"id\":1}],\"totalElements\":1}}");
        var page = await Client(handler).GetPlayLogsAsync("tok", 2, 5);
        Assert.NotNull(page);
        Assert.Equal(1, page!.Value.GetProperty("content").GetArrayLength());
        var call = handler.Calls[0];
        Assert.Contains("page=2", call.Url);
        Assert.Contains("size=5", call.Url);
        Assert.Equal("Bearer tok", call.Authorization);
    }

    // =====================================================================
    // Rating formula / rank / difficulty helpers
    // =====================================================================

    public static void CalcRating_MatchesFormulaThresholds()
    {
        // Constant 14.0: hard-coded expected values derived from
        // floor(14.0 * (score / 10000) / 100 * coefficient).
        var expectedAt14 = new (int Score, int Expected)[]
        {
            (1005000, 315), (1004999, 303), (1000000, 302), (995000, 293), (994999, 289),
            (990000, 288), (989999, 281), (985000, 279), (984999, 279), (980000, 278),
            (970000, 271), (969999, 239), (960000, 236), (959999, 225),
            (950000, 223), (949999, 202), (940000, 200), (939999, 178), (900000, 171),
            (899999, 151), (800000, 134), (799999, 125), (750000, 117), (749999, 109),
            (700000, 101), (699999, 94), (600000, 80), (599999, 67), (500000, 56),
            (499999, 48), (0, 0),
        };
        foreach (var (score, expected) in expectedAt14)
        {
            var actual = B50Normalizer.CalcRating(14.0, score);
            Assert.Equal<int?>(expected, actual, $"calc rating at constant 14.0, score {score}");
        }

        Assert.Equal<int?>(337, B50Normalizer.CalcRating(15.0, 1005000)); // 15.0 * 1.005 * 22.4 = 337.68
        Assert.Equal<int?>(308, B50Normalizer.CalcRating(13.7, 1005000)); // 13.7 * 1.005 * 22.4 = 308.4144
        Assert.Equal<int?>(281, B50Normalizer.CalcRating(12.5, 1005000)); // 12.5 * 1.005 * 22.4 = 281.4
        Assert.Equal<int?>(295, B50Normalizer.CalcRating(13.7, 1000000)); // 13.7 * 1.0 * 21.6 = 295.92
        Assert.Null(B50Normalizer.CalcRating(0.0, 1005000));
        Assert.Null(B50Normalizer.CalcRating(-1.0, 1005000));
        Assert.Null(B50Normalizer.CalcRating(14.0, -1));
        Assert.Null(B50Normalizer.CalcRating(double.NaN, 1005000));

        // Cross-check every documented threshold coefficient with an independent table.
        var coefficients = new (int Min, double Coef)[]
        {
            (1005000, 22.4), (1000000, 21.6), (995000, 21.1), (990000, 20.8), (980000, 20.3),
            (970000, 20.0), (960000, 17.6), (950000, 16.8), (940000, 15.2), (900000, 13.6),
            (800000, 12.0), (750000, 11.2), (700000, 10.4), (600000, 9.6), (500000, 8.0),
        };
        var samples = new[] { 1005000, 1002500, 1000000, 997000, 995000, 992000, 990000, 985000, 980000, 975000, 970000, 965000, 960000, 955000, 950000, 945000, 940000, 920000, 900000, 850000, 800000, 775000, 750000, 725000, 700000, 650000, 600000, 550000, 500000, 450000, 0 };
        foreach (var score in samples)
        {
            var coef = 7.0;
            foreach (var (min, c) in coefficients)
            {
                if (score >= min) { coef = c; break; }
            }
            var expected = (int)Math.Floor(13.7 * (score / 10000.0) / 100.0 * coef + 1e-9);
            Assert.Equal<int?>(expected, B50Normalizer.CalcRating(13.7, score), $"coefficient at score {score}");
        }
    }

    public static void RankLabel_ThresholdsMatchContract()
    {
        var cases = new (int Score, string Label)[]
        {
            (1005000, "SSS+"), (1004999, "SSS"), (1000000, "SSS"), (999999, "SS+"),
            (995000, "SS+"), (994999, "SS"), (990000, "SS"), (989999, "S+"),
            (985000, "S+"), (984999, "S"), (980000, "S"), (979999, "AAA"),
            (950000, "AAA"), (949999, "AA"), (920000, "AA"), (919999, "A"),
            (900000, "A"), (899999, "BBB"), (800000, "BBB"), (799999, "BB"),
            (700000, "BB"), (699999, "B"), (600000, "B"), (599999, "C"),
            (500000, "C"), (499999, "D"), (0, "D"),
        };
        foreach (var (score, label) in cases)
            Assert.Equal<string?>(label, B50Normalizer.RankLabel(score), $"rank label at {score}");
        Assert.Null(B50Normalizer.RankLabel(null));
        Assert.Null(B50Normalizer.RankLabel(-1));
    }

    public static void NormalizeDifficultyIndex_HandlesIndexesAndNames()
    {
        Assert.Equal<int?>(0, B50Normalizer.NormalizeDifficultyIndex("0"));
        Assert.Equal<int?>(1, B50Normalizer.NormalizeDifficultyIndex("1"));
        Assert.Equal<int?>(2, B50Normalizer.NormalizeDifficultyIndex("2"));
        Assert.Equal<int?>(3, B50Normalizer.NormalizeDifficultyIndex("3"));
        Assert.Equal<int?>(4, B50Normalizer.NormalizeDifficultyIndex("4"));
        Assert.Equal<int?>(3, B50Normalizer.NormalizeDifficultyIndex("3.0"));
        Assert.Equal<int?>(0, B50Normalizer.NormalizeDifficultyIndex("basic"));
        Assert.Equal<int?>(0, B50Normalizer.NormalizeDifficultyIndex("BASIC"));
        Assert.Equal<int?>(1, B50Normalizer.NormalizeDifficultyIndex("Advanced"));
        Assert.Equal<int?>(2, B50Normalizer.NormalizeDifficultyIndex("EXPERT"));
        Assert.Equal<int?>(3, B50Normalizer.NormalizeDifficultyIndex("MASTER"));
        Assert.Equal<int?>(3, B50Normalizer.NormalizeDifficultyIndex(" Master "));
        Assert.Equal<int?>(4, B50Normalizer.NormalizeDifficultyIndex("Re:MASTER"));
        Assert.Equal<int?>(4, B50Normalizer.NormalizeDifficultyIndex("Re:Master"));
        Assert.Equal<int?>(4, B50Normalizer.NormalizeDifficultyIndex("remaster"));
        Assert.Equal<int?>(4, B50Normalizer.NormalizeDifficultyIndex("Re：MASTER"), "full-width colon");
        Assert.Equal<int?>(4, B50Normalizer.NormalizeDifficultyIndex("Re-Master"));
        Assert.Null(B50Normalizer.NormalizeDifficultyIndex("5"));
        Assert.Null(B50Normalizer.NormalizeDifficultyIndex("-1"));
        Assert.Null(B50Normalizer.NormalizeDifficultyIndex("utage"));
        Assert.Null(B50Normalizer.NormalizeDifficultyIndex(""));
        Assert.Null(B50Normalizer.NormalizeDifficultyIndex(null));

        Assert.Equal("BASIC", B50Normalizer.DifficultyName(0));
        Assert.Equal("ADVANCED", B50Normalizer.DifficultyName(1));
        Assert.Equal("EXPERT", B50Normalizer.DifficultyName(2));
        Assert.Equal("MASTER", B50Normalizer.DifficultyName(3));
        Assert.Equal("Re:MASTER", B50Normalizer.DifficultyName(4));
        Assert.Null(B50Normalizer.DifficultyName(5));
        Assert.Null(B50Normalizer.DifficultyName(null));
    }

    public static void ProfileIconUrl_FormatsSixDigits()
    {
        Assert.Equal(IconBase + "000001.png", B50Normalizer.ProfileIconUrl(1));
        Assert.Equal(IconBase + "000000.png", B50Normalizer.ProfileIconUrl(0));
        Assert.Equal(IconBase + "123456.png", B50Normalizer.ProfileIconUrl(123456));
        Assert.Equal(IconBase + "012345.png", B50Normalizer.ProfileIconUrl(12345));
        Assert.Null(B50Normalizer.ProfileIconUrl(null));
        Assert.Null(B50Normalizer.ProfileIconUrl(-1));
    }

    // =====================================================================
    // Normalize
    // =====================================================================

    public static void Normalize_BasicPayload_SortsRanksTotalsAndPlayer()
    {
        var rating = Parse("""
        {
          "rating": 1525,
          "bestRatingList": [
            {"musicId": 1001, "musicName": "Alpha", "level": 3, "ratingBase": 140, "score": 1000000, "rating": 302},
            {"musicId": 1002, "musicName": "Beta",  "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315},
            {"musicId": 1003, "musicName": "Gamma", "level": 4, "ratingBase": 147, "score": 1000000, "rating": 300}
          ],
          "newRatingList": [
            {"musicId": 2001, "musicName": "New One", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315},
            {"musicId": 2002, "musicName": "New Two", "level": 3, "ratingBase": 140, "score": 995000,  "rating": 293}
          ]
        }
        """);
        var profile = Parse("""
        {"userName": "Tester", "playerRating": 1525, "highestRating": 1700, "playCount": 123, "iconId": 1}
        """);
        var before = DateTimeOffset.Now.AddSeconds(-5);
        var payload = B50Normalizer.Normalize(profile, rating, null);

        Assert.True(payload.Ok);
        Assert.False(payload.Demo);
        Assert.True(payload.FetchedAt >= before && payload.FetchedAt <= DateTimeOffset.Now.AddSeconds(5), "FetchedAt is current");

        // stable sort by rating descending, rank from 1
        Assert.SequenceEqual(new[] { 1002, 1001, 1003 }, payload.Best35.Select(e => e.MusicId));
        Assert.SequenceEqual(new[] { 1, 2, 3 }, payload.Best35.Select(e => e.Rank));
        Assert.SequenceEqual(new[] { 2001, 2002 }, payload.New15.Select(e => e.MusicId));
        Assert.SequenceEqual(new[] { 1, 2 }, payload.New15.Select(e => e.Rank));

        Assert.Equal(917, payload.Totals.Best35);
        Assert.Equal(608, payload.Totals.New15);
        Assert.Equal(1525, payload.Totals.Total);

        Assert.Equal("Tester", payload.Player.UserName);
        Assert.Equal(1525, payload.Player.Rating);
        Assert.Equal(1700, payload.Player.HighestRating);
        Assert.Equal(123, payload.Player.PlayCount);
        Assert.Equal(1, payload.Player.IconId);
        Assert.Equal(IconBase + "000001.png", payload.Player.IconUrl);
        Assert.Equal("日服 1.71", payload.Player.VersionLabel);
        Assert.Equal(1, payload.Warnings.Count, "only the no-catalog warning");
        Assert.Contains("本地曲库", payload.Warnings[0]);

        var beta = payload.Best35[0];
        Assert.Equal(1002, beta.MusicId);
        Assert.Equal("Beta", beta.Title);
        Assert.Null(beta.Artist);
        Assert.Equal(3, beta.DifficultyIndex);
        Assert.Equal("MASTER", beta.Difficulty);
        Assert.Equal(14.0, beta.Constant);
        Assert.Equal("14.0", beta.LevelText);
        Assert.Equal(100.5, beta.Achievement);
        Assert.Equal(1005000, beta.Score);
        Assert.Equal("SSS+", beta.RankLabel);
        Assert.Equal(315, beta.Rating);
        Assert.Equal(140, beta.RatingBase);
        Assert.Equal("/api/jacket/001002", beta.Jacket);
        Assert.Null(beta.Genre);
        Assert.Null(beta.VersionId);
        Assert.Null(beta.VersionName);
        Assert.False(beta.IsNew);

        var gamma = payload.Best35[2];
        Assert.Equal(1003, gamma.MusicId);
        Assert.Equal(4, gamma.DifficultyIndex);
        Assert.Equal("Re:MASTER", gamma.Difficulty);
        Assert.Equal(14.7, gamma.Constant);
        Assert.Equal("14.7", gamma.LevelText);
        Assert.Equal(147, gamma.RatingBase);
        Assert.Equal("SSS", gamma.RankLabel);

        var firstNew = payload.New15[0];
        Assert.Equal(2001, firstNew.MusicId);
        Assert.True(firstNew.IsNew);
        Assert.Equal("/api/jacket/002001", firstNew.Jacket);
        Assert.True(payload.New15.All(e => e.IsNew));
        Assert.True(payload.Best35.All(e => !e.IsNew));
    }

    public static void Normalize_SerializesContractFieldNames()
    {
        var rating = Parse("""
        {"rating": 315, "bestRatingList": [
          {"musicId": 1002, "musicName": "Beta", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ], "newRatingList": []}
        """);
        var profile = Parse("""{"userName":"Tester","playerRating":315,"highestRating":353,"playCount":1,"iconId":1}""");
        var payload = B50Normalizer.Normalize(profile, rating, null);
        var json = JsonSerializer.Serialize(payload); // no naming policy: attributes must carry camelCase
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        foreach (var name in new[] { "ok", "demo", "fetchedAt", "player", "best35", "new15", "totals", "warnings" })
            Assert.True(root.TryGetProperty(name, out _), "payload property " + name);
        foreach (var name in new[] { "userName", "rating", "highestRating", "playCount", "iconId", "iconUrl", "versionLabel" })
            Assert.True(root.GetProperty("player").TryGetProperty(name, out _), "player property " + name);
        foreach (var name in new[] { "best35", "new15", "total" })
            Assert.True(root.GetProperty("totals").TryGetProperty(name, out _), "totals property " + name);

        Assert.Equal(JsonValueKind.String, root.GetProperty("fetchedAt").ValueKind);
        Assert.True(Regex.IsMatch(root.GetProperty("fetchedAt").GetString() ?? "",
                @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:\d{2}$"),
            "fetchedAt uses ISO-8601 seconds with offset: " + root.GetProperty("fetchedAt").GetString());
        var entry = root.GetProperty("best35")[0];
        var expected = new[]
        {
            "rank", "musicId", "title", "artist", "difficultyIndex", "difficulty", "constant",
            "levelText", "achievement", "score", "rankLabel", "rating", "ratingBase", "jacket",
            "genre", "versionId", "versionName", "isNew",
        };
        foreach (var name in expected)
            Assert.True(entry.TryGetProperty(name, out _), "entry property " + name);
        Assert.Equal(expected.Length, entry.EnumerateObject().Count(), "entry has exactly the contract fields");
        Assert.Equal("SSS+", entry.GetProperty("rankLabel").GetString());
        Assert.Equal(14.0, entry.GetProperty("constant").GetDouble());
        Assert.Equal(100.5, entry.GetProperty("achievement").GetDouble());
        Assert.Equal(1, entry.GetProperty("rank").GetInt32());
        Assert.True(entry.GetProperty("isNew").ValueKind == JsonValueKind.False);
    }

    public static void Normalize_ProfileRatingMismatch_WarnsAndPrefersProfile()
    {
        var rating = Parse("""
        {"rating": 1, "bestRatingList": [
          {"musicId": 7, "musicName": "Solo", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ], "newRatingList": []}
        """);
        var profile = Parse("""{"userName":"P","playerRating":400,"highestRating":450,"playCount":10,"iconId":2}""");
        var payload = B50Normalizer.Normalize(profile, rating, null);

        Assert.Equal(315, payload.Totals.Total, "totals still come from the entries");
        Assert.Equal(400, payload.Player.Rating, "profile rating wins");
        Assert.Equal(450, payload.Player.HighestRating);
        Assert.Equal(2, payload.Player.IconId);
        Assert.Equal(IconBase + "000002.png", payload.Player.IconUrl);
        Assert.True(payload.Warnings.Any(w => w.Contains("不一致")), "mismatch warning expected");
        Assert.True(payload.Warnings.Any(w => w.Contains("315") && w.Contains("400")), "warning mentions both values");
    }

    public static void Normalize_NoProfile_UsesTotalsAndFallbackVersionLabel()
    {
        var rating = Parse("""
        {"bestRatingList": [
          {"musicId": 8, "musicName": "Only", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, null);
        Assert.Null(payload.Player.UserName);
        Assert.Equal(315, payload.Player.Rating);
        Assert.Equal(315, payload.Totals.Total);
        Assert.Null(payload.Player.HighestRating);
        Assert.Null(payload.Player.PlayCount);
        Assert.Null(payload.Player.IconId);
        Assert.Null(payload.Player.IconUrl);
        Assert.Equal("日服 1.71", payload.Player.VersionLabel);
        Assert.False(payload.Warnings.Any(w => w.Contains("不一致")));

        // Undefined JsonElement profile behaves exactly like null.
        var payload2 = B50Normalizer.Normalize(default(JsonElement), rating, null);
        Assert.Null(payload2.Player.UserName);
        Assert.Equal(315, payload2.Player.Rating);
        Assert.Equal("日服 1.71", payload2.Player.VersionLabel);
    }

    public static void Normalize_WithRealCatalog_FillsEntryFields()
    {
        var cat = RealCatalog.Value;
        if (cat is null) return; // environment without game data

        var rating = Parse("""
        {"rating": 315, "bestRatingList": [
          {"musicId": 12023, "level": 3, "ratingBase": 140, "score": 1005000}
        ], "newRatingList": []}
        """);
        var profile = Parse("""{"userName":"Tester","playerRating":315,"highestRating":353,"playCount":1,"iconId":1}""");
        var payload = B50Normalizer.Normalize(profile, rating, cat);

        var song = cat.GetSong(12023);
        Assert.NotNull(song);
        Assert.Equal("Dear Player 2", song!.Title);
        Assert.Equal("tn-shi", song.Artist);
        Assert.Equal(12023, song.Id);
        Assert.Equal(27, song.AddVersionId);
        Assert.Equal("MAGiCAL", song.AddVersionName);

        Assert.Equal(1, payload.Best35.Count);
        var e = payload.Best35[0];
        Assert.Equal(1, e.Rank);
        Assert.Equal(12023, e.MusicId);
        Assert.Equal("Dear Player 2", e.Title, "title filled from catalog");
        Assert.Equal("tn-shi", e.Artist, "artist filled from catalog");
        Assert.Equal(song.GenreName, e.Genre, "genre filled from catalog");
        Assert.True(!string.IsNullOrEmpty(e.Genre));
        Assert.Equal(3, e.DifficultyIndex);
        Assert.Equal("MASTER", e.Difficulty);
        Assert.Equal(14.0, e.Constant);
        Assert.Equal("14.0", e.LevelText);
        Assert.Equal(100.5, e.Achievement);
        Assert.Equal(1005000, e.Score);
        Assert.Equal("SSS+", e.RankLabel);
        Assert.Equal(315, e.Rating, "rating computed when missing");
        Assert.Equal(140, e.RatingBase);
        Assert.Equal("/api/jacket/012023", e.Jacket);
        Assert.Equal(27, e.VersionId);
        Assert.Equal("MAGiCAL", e.VersionName);
        Assert.False(e.IsNew);
        Assert.Equal(0, payload.New15.Count);

        Assert.Equal("日服 1.71 · MAGiCAL", payload.Player.VersionLabel);
        Assert.Equal(IconBase + "000001.png", payload.Player.IconUrl);
        Assert.Equal(315, payload.Totals.Total);
        Assert.Equal(0, payload.Warnings.Count, "complete data should not warn: " + string.Join(" | ", payload.Warnings));
    }

    public static void Normalize_WithRealCatalog_ConstantFallsBackToCatalog()
    {
        var cat = RealCatalog.Value;
        if (cat is null) return;

        var rating = Parse("""
        {"bestRatingList": [
          {"musicId": 12023, "level": 3, "score": 1005000}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, cat);
        var e = payload.Best35[0];
        Assert.Equal(14.0, e.Constant, "constant falls back to the catalog chart");
        Assert.Equal(140, e.RatingBase);
        Assert.Equal("14.0", e.LevelText);
        Assert.Equal(315, e.Rating, "formula rating: floor(14.0 * 1.005 * 22.4)");
        Assert.Equal("SSS+", e.RankLabel);
        Assert.Equal(100.5, e.Achievement);
        Assert.Equal("Dear Player 2", e.Title);
        Assert.Equal("tn-shi", e.Artist);
        Assert.Equal(0, payload.Warnings.Count, string.Join(" | ", payload.Warnings));
        Assert.Equal(315, payload.Player.Rating);
        Assert.Equal("日服 1.71 · MAGiCAL", payload.Player.VersionLabel);
    }

    public static void Normalize_FormulaFallback_WhenRatingMissing()
    {
        var rating = Parse("""
        {"bestRatingList": [
          {"musicId": 1, "title": "T1", "level": 3, "ratingBase": 137, "score": 1005000},
          {"musicId": 2, "title": "T2", "level": 3, "ratingBase": 140, "score": 1000000},
          {"musicId": 3, "title": "T3", "level": 3, "ratingBase": 140, "score": 995000},
          {"musicId": 4, "title": "T4", "level": 3, "ratingBase": 140, "score": 900000}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, null);

        Assert.SequenceEqual(new[] { 1, 2, 3, 4 }, payload.Best35.Select(e => e.MusicId));
        Assert.Equal(308, payload.Best35[0].Rating);
        Assert.Equal(302, payload.Best35[1].Rating);
        Assert.Equal(293, payload.Best35[2].Rating);
        Assert.Equal(171, payload.Best35[3].Rating);
        Assert.Equal(13.7, payload.Best35[0].Constant);
        Assert.Equal(100.5, payload.Best35[0].Achievement);
        Assert.Equal(100.0, payload.Best35[1].Achievement);
        Assert.Equal(99.5, payload.Best35[2].Achievement);
        Assert.Equal(90.0, payload.Best35[3].Achievement);
        Assert.Equal("SSS+", payload.Best35[0].RankLabel);
        Assert.Equal("SSS", payload.Best35[1].RankLabel);
        Assert.Equal("SS+", payload.Best35[2].RankLabel);
        Assert.Equal("A", payload.Best35[3].RankLabel);
        Assert.Equal(308 + 302 + 293 + 171, payload.Totals.Total);
        Assert.Equal(1, payload.Warnings.Count, string.Join(" | ", payload.Warnings));
    }

    public static void Normalize_FieldVariants_NestedMusicStringsAndPercentages()
    {
        var rating = Parse("""
        {"bestRatingList": [
          {"music": {"id": 111, "title": "Nested Song", "artist": "Nested Artist"},
           "level": "Re:MASTER", "ratingBase": 150.0, "score": 1005000},
          {"musicId": "222", "title": "String Id", "difficulty": "master",
           "ratingBase": "140", "score": "995000", "achievement": 99.5},
          {"musicId": 333, "musicName": "Percent Score", "level": 2, "constant": 12.5, "score": 100.5},
          {"musicId": 444, "musicName": "Ach Only", "level": 1, "ratingBase": 100, "achievements": 98.0},
          {"musicId": 445, "musicName": "Ach Ratio", "level": 1, "ratingBase": 100, "achievement": 0.995},
          {"musicId": "012023", "musicName": "Zero Padded", "level": 3.0, "ratingBase": 140.0, "score": 1000000.0}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, null);
        Assert.Equal(6, payload.Best35.Count);
        Assert.SequenceEqual(new[] { 111, 12023, 222, 333, 445, 444 }, payload.Best35.Select(e => e.MusicId));
        Assert.SequenceEqual(new[] { 1, 2, 3, 4, 5, 6 }, payload.Best35.Select(e => e.Rank));

        var a = payload.Best35[0];
        Assert.Equal("Nested Song", a.Title);
        Assert.Equal("Nested Artist", a.Artist);
        Assert.Equal(4, a.DifficultyIndex);
        Assert.Equal("Re:MASTER", a.Difficulty);
        Assert.Equal(15.0, a.Constant);
        Assert.Equal("15.0", a.LevelText);
        Assert.Equal(150, a.RatingBase);
        Assert.Equal("/api/jacket/000111", a.Jacket);
        Assert.Equal(337, a.Rating, "floor(15.0 * 1.005 * 22.4)");
        Assert.Equal(100.5, a.Achievement);
        Assert.Equal("SSS+", a.RankLabel);

        var b = payload.Best35[2];
        Assert.Equal("String Id", b.Title);
        Assert.Equal(3, b.DifficultyIndex);
        Assert.Equal("MASTER", b.Difficulty);
        Assert.Equal(14.0, b.Constant);
        Assert.Equal(140, b.RatingBase);
        Assert.Equal(995000, b.Score);
        Assert.Equal(99.5, b.Achievement);
        Assert.Equal(293, b.Rating, "floor(14.0 * 0.995 * 21.1)");
        Assert.Equal("SS+", b.RankLabel);
        Assert.Equal("/api/jacket/000222", b.Jacket);

        var c = payload.Best35[3];
        Assert.Equal("Percent Score", c.Title);
        Assert.Equal(2, c.DifficultyIndex);
        Assert.Equal("EXPERT", c.Difficulty);
        Assert.Equal(12.5, c.Constant, "raw constant used when ratingBase missing");
        Assert.Equal(125, c.RatingBase);
        Assert.Equal("12.5", c.LevelText);
        Assert.Equal(1005000, c.Score, "score 100.5 is treated as a percentage");
        Assert.Equal(100.5, c.Achievement);
        Assert.Equal(281, c.Rating, "floor(12.5 * 1.005 * 22.4)");
        Assert.Equal("SSS+", c.RankLabel);

        var d = payload.Best35[4];
        Assert.Equal("Ach Ratio", d.Title);
        Assert.Equal(995000, d.Score, "achievement ratio 0.995 -> 99.5%");
        Assert.Equal(99.5, d.Achievement);
        Assert.Equal(209, d.Rating, "floor(10.0 * 0.995 * 21.1)");
        Assert.Equal("SS+", d.RankLabel);

        var e = payload.Best35[5];
        Assert.Equal("Ach Only", e.Title);
        Assert.Equal(980000, e.Score, "achievement percentage 98.0 -> 980000");
        Assert.Equal(98.0, e.Achievement);
        Assert.Equal(198, e.Rating, "floor(10.0 * 0.98 * 20.3)");
        Assert.Equal("S", e.RankLabel);

        var f = payload.Best35[1];
        Assert.Equal(12023, f.MusicId, "zero padded musicId string converted to int");
        Assert.Equal("/api/jacket/012023", f.Jacket);
        Assert.Equal(3, f.DifficultyIndex);
        Assert.Equal(1000000, f.Score);
        Assert.Equal(100.0, f.Achievement);
        Assert.Equal(302, f.Rating);
        Assert.Equal("SSS", f.RankLabel);

        Assert.Equal(1, payload.Warnings.Count, "only the no-catalog warning: " + string.Join(" | ", payload.Warnings));
    }

    public static void Normalize_StableSortOnTies()
    {
        var rating = Parse("""
        {"bestRatingList": [
          {"musicId": 11, "musicName": "Tie A", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315},
          {"musicId": 12, "musicName": "Tie B", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315},
          {"musicId": 13, "musicName": "Tie C", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, null);
        Assert.SequenceEqual(new[] { 11, 12, 13 }, payload.Best35.Select(e => e.MusicId), "ties keep server order");
        Assert.SequenceEqual(new[] { 1, 2, 3 }, payload.Best35.Select(e => e.Rank));
        Assert.Equal(945, payload.Totals.Total);
    }

    public static void Normalize_NonObjectInputs_AreTolerated()
    {
        var p1 = B50Normalizer.Normalize(null, default(JsonElement), null);
        Assert.Equal(0, p1.Best35.Count);
        Assert.Equal(0, p1.New15.Count);
        Assert.Equal(0, p1.Totals.Total);
        Assert.Equal(0, p1.Player.Rating);
        Assert.Null(p1.Player.UserName);
        Assert.Equal("日服 1.71", p1.Player.VersionLabel);
        Assert.True(p1.Warnings.Any(w => w.Contains("Rating 数据为空")), "rating warning expected");
        Assert.True(p1.Warnings.Any(w => w.Contains("本地曲库")), "catalog warning expected");
        Assert.NotNull(p1.Warnings);
        Assert.NotNull(p1.Best35);
        Assert.NotNull(p1.New15);
        Assert.NotNull(p1.Player);
        Assert.NotNull(p1.Totals);

        using var jsonNull = JsonDocument.Parse("null");
        var p2 = B50Normalizer.Normalize(jsonNull.RootElement, jsonNull.RootElement, null);
        Assert.Equal(0, p2.Best35.Count);
        Assert.Equal(0, p2.Totals.Total);
        Assert.Equal(0, p2.Player.Rating);

        using var jsonArray = JsonDocument.Parse("[1,2,3]");
        var p3 = B50Normalizer.Normalize(jsonArray.RootElement, jsonArray.RootElement, null);
        Assert.Equal(0, p3.Best35.Count);
        Assert.Equal(0, p3.Totals.Total);
    }

    public static void Normalize_MissingBestList_WarnsAndKeepsNewList()
    {
        var rating = Parse("""
        {"bestRatingList": null, "newRatingList": [
          {"musicId": 5, "title": "Only New", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ]}
        """);
        var payload = B50Normalizer.Normalize(null, rating, null);
        Assert.Equal(0, payload.Best35.Count);
        Assert.Equal(1, payload.New15.Count);
        Assert.Equal(315, payload.New15[0].Rating);
        Assert.True(payload.New15[0].IsNew);
        Assert.Equal(315, payload.Totals.Total);
        Assert.True(payload.Warnings.Any(w => w.Contains("bestRatingList")), "missing list warning expected");

        var bothMissing = Parse("""{"rating": 100}""");
        var p2 = B50Normalizer.Normalize(null, bothMissing, null);
        Assert.Equal(0, p2.Best35.Count);
        Assert.Equal(0, p2.New15.Count);
        Assert.True(p2.Warnings.Any(w => w.Contains("bestRatingList")));
        Assert.True(p2.Warnings.Any(w => w.Contains("newRatingList")));
    }

    public static void Normalize_UnknownMusicIdWithCatalog_Warns()
    {
        var cat = RealCatalog.Value;
        if (cat is null) return;

        var rating = Parse("""
        {"bestRatingList": [
          {"musicId": 999999, "musicName": "Ghost Song", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, cat);
        var e = payload.Best35[0];
        Assert.Equal(999999, e.MusicId);
        Assert.Equal("Ghost Song", e.Title);
        Assert.Equal(14.0, e.Constant, "ratingBase still gives the constant");
        Assert.Equal(315, e.Rating);
        Assert.Equal("/api/jacket/999999", e.Jacket);
        Assert.Null(e.Artist);
        Assert.Null(e.Genre);
        Assert.Null(e.VersionId);
        Assert.Null(e.VersionName);
        Assert.True(payload.Warnings.Any(w => w.Contains("本地曲库未找到") && w.Contains("999999")),
            "missing catalog entry warning expected: " + string.Join(" | ", payload.Warnings));
        Assert.Equal(1, payload.Warnings.Count, string.Join(" | ", payload.Warnings));
    }

    public static void Normalize_InvalidItemsSkipped_Warns()
    {
        var rating = Parse("""
        {"bestRatingList": [
          null,
          {},
          {"musicId": "abc"},
          {"musicId": 123, "title": "Only Id"}
        ], "newRatingList": []}
        """);
        var payload = B50Normalizer.Normalize(null, rating, null);
        Assert.Equal(1, payload.Best35.Count);
        Assert.Equal(123, payload.Best35[0].MusicId);
        Assert.Equal("Only Id", payload.Best35[0].Title);
        Assert.Equal(0, payload.Totals.Total, "entry without rating contributes 0");
        Assert.Null(payload.Best35[0].Rating);
        Assert.True(payload.Warnings.Any(w => w.Contains("无法解析")), "unparseable item warning expected");
        Assert.True(payload.Warnings.Any(w => w.Contains("缺少有效 musicId")), "missing musicId warning expected");
        Assert.True(payload.Warnings.Any(w => w.Contains("musicId=123") && w.Contains("缺少难度信息")), "missing difficulty warning expected");
        Assert.True(payload.Warnings.Any(w => w.Contains("musicId=123") && w.Contains("缺少定数")), "missing constant warning expected");
        Assert.True(payload.Warnings.Any(w => w.Contains("musicId=123") && w.Contains("缺少成绩")), "missing score warning expected");
    }

    public static void Normalize_DataEnvelope_IsAccepted()
    {
        var profile = Parse("""
        {"code":0,"data":{"userName":"Wrap","playerRating":315,"highestRating":353,"playCount":3,"iconId":7}}
        """);
        var rating = Parse("""
        {"code":0,"data":{"rating":315,"bestRatingList":[
          {"musicId": 31, "title": "Wrapped", "level": 3, "ratingBase": 140, "score": 1005000, "rating": 315}
        ],"newRatingList":[]}}
        """);
        var payload = B50Normalizer.Normalize(profile, rating, null);
        Assert.Equal("Wrap", payload.Player.UserName);
        Assert.Equal(315, payload.Player.Rating);
        Assert.Equal(1, payload.Best35.Count);
        Assert.Equal("Wrapped", payload.Best35[0].Title);
        Assert.Equal(315, payload.Totals.Total);
        Assert.Equal(1, payload.Warnings.Count, string.Join(" | ", payload.Warnings));
    }

    // =====================================================================
    // Demo
    // =====================================================================

    public static void Demo_RealCatalog_StructureAndFormula()
    {
        var cat = RealCatalog.Value;
        if (cat is null) return;

        var now = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(8));
        var payload = DemoB50.Generate(cat, now);

        Assert.True(payload.Ok);
        Assert.True(payload.Demo);
        Assert.Equal(now, payload.FetchedAt);
        Assert.Equal(35, payload.Best35.Count, "Best 35 size");
        Assert.Equal(15, payload.New15.Count, "New 15 size");
        Assert.Equal(0, payload.Warnings.Count, "complete catalog should not warn: " + string.Join(" | ", payload.Warnings));

        Assert.Equal("MaiDeck 演示", payload.Player.UserName);
        Assert.Equal(1286, payload.Player.PlayCount);
        Assert.Equal(1, payload.Player.IconId);
        Assert.Equal(IconBase + "000001.png", payload.Player.IconUrl);
        Assert.Equal("日服 1.71 · MAGiCAL", payload.Player.VersionLabel);
        Assert.Equal(payload.Totals.Total, payload.Player.Rating);
        Assert.Equal(payload.Totals.Total + 138, payload.Player.HighestRating);
        Assert.Equal(cat.LatestVersion.Id, 27);
        Assert.Equal(cat.Songs.Count, 1676);

        var bestSum = payload.Best35.Sum(e => e.Rating ?? 0);
        var newSum = payload.New15.Sum(e => e.Rating ?? 0);
        Assert.Equal(bestSum, payload.Totals.Best35);
        Assert.Equal(newSum, payload.Totals.New15);
        Assert.Equal(bestSum + newSum, payload.Totals.Total);
        Assert.True(payload.Totals.Total > 10000 && payload.Totals.Total < 17000, "realistic total: " + payload.Totals.Total);

        // ordering + ranks
        for (var i = 1; i < payload.Best35.Count; i++)
            Assert.True(payload.Best35[i - 1].Rating >= payload.Best35[i].Rating, "Best 35 sorted descending");
        for (var i = 1; i < payload.New15.Count; i++)
            Assert.True(payload.New15[i - 1].Rating >= payload.New15[i].Rating, "New 15 sorted descending");
        Assert.SequenceEqual(Enumerable.Range(1, 35), payload.Best35.Select(e => e.Rank));
        Assert.SequenceEqual(Enumerable.Range(1, 15), payload.New15.Select(e => e.Rank));

        // no duplicate song or song+difficulty within a list
        Assert.Equal(35, payload.Best35.Select(e => e.MusicId).Distinct().Count(), "Best 35 songs unique");
        Assert.Equal(35, payload.Best35.Select(e => (e.MusicId, e.DifficultyIndex)).Distinct().Count(), "Best 35 song+difficulty unique");
        Assert.Equal(15, payload.New15.Select(e => e.MusicId).Distinct().Count(), "New 15 songs unique");
        Assert.Equal(15, payload.New15.Select(e => (e.MusicId, e.DifficultyIndex)).Distinct().Count(), "New 15 song+difficulty unique");

        // best35 should span multiple versions, new15 must be exclusively the latest version
        var versions = payload.Best35.Select(e => e.VersionId).Distinct().ToList();
        Assert.True(versions.Count >= 5, $"Best 35 should cover multiple versions, got {versions.Count}");
        Assert.True(payload.New15.All(e => e.VersionId == cat.LatestVersion.Id), "New 15 all from latest version");
        Assert.True(payload.Best35.All(e => !e.IsNew));
        Assert.True(payload.New15.All(e => e.IsNew));

        var all = payload.Best35.Concat(payload.New15).ToList();
        foreach (var e in all)
        {
            var song = cat.GetSong(e.MusicId);
            Assert.NotNull(song, $"musicId {e.MusicId} must exist in the local JP 1.71 catalog");
            Assert.Equal(song!.Title, e.Title);
            Assert.Equal(song.Artist, e.Artist);
            Assert.Equal(song.GenreName, e.Genre);
            Assert.Equal(song.AddVersionId, e.VersionId, $"versionId for {e.MusicId}");
            Assert.Equal(song.AddVersionName, e.VersionName, $"versionName for {e.MusicId}");
            Assert.True(e.DifficultyIndex is >= 0 and <= 4, $"difficulty index for {e.MusicId}");
            Assert.Equal(B50Normalizer.DifficultyNames[e.DifficultyIndex!.Value], e.Difficulty);
            var chart = song.GetChart(e.DifficultyIndex!.Value);
            Assert.NotNull(chart);
            Assert.True(chart!.Enabled, $"chart enabled for {e.MusicId}");
            Assert.True(chart.Constant > 0);
            Assert.True(Math.Abs(chart.Constant - e.Constant!.Value) < 1e-6, $"constant for {e.MusicId}: {e.Constant} vs {chart.Constant}");
            Assert.Equal((int)Math.Round(chart.Constant * 10), e.RatingBase);
            Assert.Equal(e.Constant!.Value.ToString("0.0", CultureInfo.InvariantCulture), e.LevelText);
            Assert.Equal($"/api/jacket/{e.MusicId:000000}", e.Jacket);

            Assert.True(e.Score is >= 500000 and <= 1005000, $"score range for {e.MusicId}: {e.Score}");
            Assert.True(Math.Abs(Math.Round(e.Score!.Value / 10000.0, 4) - e.Achievement!.Value) < 1e-6, $"achievement for {e.MusicId}");
            Assert.True(Math.Abs(e.Score.Value / 10000.0 - e.Achievement.Value) < 1e-6, $"achievement == score/10000 for {e.MusicId}");
            var expectedRating = (int)Math.Floor(chart.Constant * (e.Score.Value / 10000.0) / 100.0 * CoefficientFor(e.Score.Value) + 1e-9);
            Assert.Equal(expectedRating, e.Rating, $"rating formula for {e.MusicId}");
            Assert.Equal(B50Normalizer.CalcRating(chart.Constant, e.Score.Value), e.Rating);
            Assert.Equal(ExpectedRank(e.Score.Value), e.RankLabel, $"rankLabel for {e.MusicId}");
            Assert.Equal(B50Normalizer.RankLabel(e.Score), e.RankLabel);
        }

        // realistic spread: not everything is an AP, and there are several labels
        Assert.True(all.Any(e => e.Score == 1005000), "some SSS+ achievements expected");
        Assert.True(all.Any(e => e.RankLabel == "SSS"), "some SSS expected");
        Assert.True(all.Any(e => e.RankLabel == "SS+" || e.RankLabel == "SS" || e.RankLabel == "S"), "some 99%-ish scores expected");
    }

    public static void Demo_RealCatalog_Deterministic()
    {
        var cat = RealCatalog.Value;
        if (cat is null) return;

        var now = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(8));
        var p1 = DemoB50.Generate(cat, now);
        var p2 = DemoB50.Generate(cat, now);
        Assert.Equal(JsonSerializer.Serialize(p1, WebJson), JsonSerializer.Serialize(p2, WebJson), "same input -> identical payload");

        var later = DemoB50.Generate(cat, now.AddHours(3));
        Assert.Equal(now.AddHours(3), later.FetchedAt);
        Assert.Equal(p1.Totals.Total, later.Totals.Total);
        Assert.SequenceEqual(p1.Best35.Select(e => (e.MusicId, e.Score, e.Rating)), later.Best35.Select(e => (e.MusicId, e.Score, e.Rating)));
        Assert.SequenceEqual(p1.New15.Select(e => (e.MusicId, e.Score, e.Rating)), later.New15.Select(e => (e.MusicId, e.Score, e.Rating)));
    }

    public static void Demo_FakeCatalog_CountsDedupAndFormula()
    {
        var cat = FakeCatalog.Value;
        var now = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(8));
        var payload = DemoB50.Generate(cat, now);

        Assert.True(payload.Ok);
        Assert.True(payload.Demo);
        Assert.Equal(now, payload.FetchedAt);
        Assert.Equal(35, payload.Best35.Count);
        Assert.Equal(15, payload.New15.Count);
        Assert.Equal("MaiDeck 演示", payload.Player.UserName);
        Assert.Equal(1286, payload.Player.PlayCount);
        Assert.Equal(1, payload.Player.IconId);
        Assert.Equal(IconBase + "000001.png", payload.Player.IconUrl);
        Assert.Equal("日服 1.71 · FakeLatest", payload.Player.VersionLabel);
        Assert.Equal(payload.Totals.Total, payload.Player.Rating);
        Assert.Equal(payload.Totals.Total + 138, payload.Player.HighestRating);
        Assert.Equal(payload.Best35.Sum(e => e.Rating ?? 0), payload.Totals.Best35);
        Assert.Equal(payload.New15.Sum(e => e.Rating ?? 0), payload.Totals.New15);
        Assert.Equal(payload.Totals.Best35 + payload.Totals.New15, payload.Totals.Total);
        Assert.Equal(0, payload.Warnings.Count, string.Join(" | ", payload.Warnings));

        Assert.Equal(35, payload.Best35.Select(e => e.MusicId).Distinct().Count());
        Assert.Equal(35, payload.Best35.Select(e => (e.MusicId, e.DifficultyIndex)).Distinct().Count());
        Assert.Equal(15, payload.New15.Select(e => e.MusicId).Distinct().Count());
        Assert.Equal(15, payload.New15.Select(e => (e.MusicId, e.DifficultyIndex)).Distinct().Count());
        Assert.True(payload.New15.All(e => e.VersionId == 12), "New 15 only from FakeLatest");
        Assert.True(payload.Best35.All(e => !e.IsNew));
        Assert.True(payload.New15.All(e => e.IsNew));
        Assert.True(payload.Best35.Select(e => e.VersionId).Distinct().Count() >= 2, "fake Best 35 spans versions");

        var all = payload.Best35.Concat(payload.New15).ToList();
        foreach (var e in all)
        {
            var song = cat.GetSong(e.MusicId);
            Assert.NotNull(song, $"fake catalog song {e.MusicId}");
            Assert.Equal(song!.Title, e.Title);
            Assert.Equal(song.Artist, e.Artist);
            Assert.Equal("maimai", e.Genre);
            Assert.Equal(song.AddVersionId, e.VersionId);
            Assert.Equal(song.AddVersionName, e.VersionName);
            var chart = song.GetChart(e.DifficultyIndex!.Value);
            Assert.NotNull(chart);
            Assert.True(chart!.Enabled && chart.Constant > 0);
            Assert.True(Math.Abs(chart.Constant - e.Constant!.Value) < 1e-6, $"constant for fake {e.MusicId}");
            Assert.Equal((int)Math.Round(chart.Constant * 10), e.RatingBase);
            Assert.Equal(B50Normalizer.CalcRating(chart.Constant, e.Score!.Value), e.Rating);
            Assert.Equal(ExpectedRank(e.Score!.Value), e.RankLabel);
            Assert.True(e.Score is >= 500000 and <= 1005000);
        }
        for (var i = 0; i < payload.Best35.Count; i++)
        {
            Assert.Equal(i + 1, payload.Best35[i].Rank);
            if (i > 0) Assert.True(payload.Best35[i - 1].Rating >= payload.Best35[i].Rating);
        }
        for (var i = 0; i < payload.New15.Count; i++)
        {
            Assert.Equal(i + 1, payload.New15[i].Rank);
            if (i > 0) Assert.True(payload.New15[i - 1].Rating >= payload.New15[i].Rating);
        }
    }

    public static void Demo_InsufficientCatalog_WarnsAndStillWorks()
    {
        var cat = BuildFakeCatalog((12, "TinyLatest", 3, 13.0));
        var now = new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.FromHours(8));
        var payload = DemoB50.Generate(cat, now);

        Assert.True(payload.Ok);
        Assert.True(payload.Demo);
        Assert.Equal(now, payload.FetchedAt);
        Assert.Equal(3, payload.Best35.Count, "all available songs in Best 35");
        Assert.Equal(3, payload.New15.Count, "all available latest-version songs in New 15");
        Assert.True(payload.Warnings.Any(w => w.Contains("Best 35") && w.Contains("35")), "Best 35 shortfall warning");
        Assert.True(payload.Warnings.Any(w => w.Contains("New 15") && w.Contains("TinyLatest")), "New 15 shortfall warning");
        Assert.Equal(payload.Best35.Sum(e => e.Rating ?? 0), payload.Totals.Best35);
        Assert.Equal(payload.New15.Sum(e => e.Rating ?? 0), payload.Totals.New15);
        Assert.Equal(payload.Totals.Total, payload.Player.Rating);
        Assert.Equal(payload.Totals.Total + 138, payload.Player.HighestRating);
        Assert.Equal("日服 1.71 · TinyLatest", payload.Player.VersionLabel);
        Assert.True(payload.Best35.All(e => cat.GetSong(e.MusicId) is not null));
        Assert.True(payload.New15.All(e => e.VersionId == 12 && e.IsNew));
    }

    public static void Demo_NullCatalog_Graceful()
    {
        var now = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(8));
        var payload = DemoB50.Generate(null!, now);

        Assert.True(payload.Ok);
        Assert.True(payload.Demo);
        Assert.Equal(now, payload.FetchedAt);
        Assert.Equal(0, payload.Best35.Count);
        Assert.Equal(0, payload.New15.Count);
        Assert.Equal(0, payload.Totals.Total);
        Assert.Equal(0, payload.Totals.Best35);
        Assert.Equal(0, payload.Totals.New15);
        Assert.Equal("MaiDeck 演示", payload.Player.UserName);
        Assert.Equal(0, payload.Player.Rating);
        Assert.Equal(138, payload.Player.HighestRating, "highestRating = total + 138");
        Assert.Equal(1286, payload.Player.PlayCount);
        Assert.Equal(1, payload.Player.IconId);
        Assert.Equal(IconBase + "000001.png", payload.Player.IconUrl);
        Assert.Equal("日服 1.71", payload.Player.VersionLabel);
        Assert.True(payload.Warnings.Count > 0 && payload.Warnings.Any(w => w.Contains("本地曲库")), "warning expected");
    }

    // =====================================================================
    // Demo helpers: independent formula / label expectations
    // =====================================================================

    private static double CoefficientFor(int score)
    {
        if (score >= 1005000) return 22.4;
        if (score >= 1000000) return 21.6;
        if (score >= 995000) return 21.1;
        if (score >= 990000) return 20.8;
        if (score >= 980000) return 20.3;
        if (score >= 970000) return 20.0;
        if (score >= 960000) return 17.6;
        if (score >= 950000) return 16.8;
        if (score >= 940000) return 15.2;
        if (score >= 900000) return 13.6;
        if (score >= 800000) return 12.0;
        if (score >= 750000) return 11.2;
        if (score >= 700000) return 10.4;
        if (score >= 600000) return 9.6;
        if (score >= 500000) return 8.0;
        return 7.0;
    }

    private static string ExpectedRank(int score)
    {
        if (score >= 1005000) return "SSS+";
        if (score >= 1000000) return "SSS";
        if (score >= 995000) return "SS+";
        if (score >= 990000) return "SS";
        if (score >= 985000) return "S+";
        if (score >= 980000) return "S";
        if (score >= 950000) return "AAA";
        if (score >= 920000) return "AA";
        if (score >= 900000) return "A";
        if (score >= 800000) return "BBB";
        if (score >= 700000) return "BB";
        if (score >= 600000) return "B";
        if (score >= 500000) return "C";
        return "D";
    }

    // =====================================================================
    // Fake catalog built from minimal Music.xml files (no game data needed)
    // =====================================================================

    private static Catalog BuildFakeCatalog(params (int VersionId, string VersionName, int Count, double BaseConstant)[] groups)
    {
        var root = Path.Combine(Path.GetTempPath(), "maideck-aqua-fake-" + Guid.NewGuid().ToString("N"));
        var sa = Path.Combine(root, "StreamingAssets");
        Directory.CreateDirectory(Path.Combine(sa, "A000", "music"));
        var nextId = 10000;
        foreach (var (versionId, versionName, count, baseConstant) in groups)
        {
            for (var i = 0; i < count; i++)
            {
                var id = nextId++;
                var constant = Math.Round(baseConstant + i * 0.1, 1);
                var master = SplitConstant(constant);
                // Every fifth song also has an enabled Re:MASTER chart with a slightly higher
                // constant, so the demo's "highest enabled chart" selection is exercised.
                (int Level, int Dec)? reMaster = i % 5 == 0 ? SplitConstant(Math.Round(constant + 0.2, 1)) : null;
                var xml = BuildMusicXml(id, $"{versionName} Song {i:00}", $"Artist {versionName}", versionId, versionName,
                    master.Level, master.Dec, reMaster);
                var dir = Path.Combine(sa, "A000", "music", $"music{id:000000}");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "Music.xml"), xml, new UTF8Encoding(false));
            }
        }
        return new Catalog(sa);
    }

    private static (int Level, int Dec) SplitConstant(double constant)
    {
        var level = (int)Math.Floor(constant + 1e-9);
        var dec = (int)Math.Round((constant - level) * 10.0, MidpointRounding.AwayFromZero);
        if (dec >= 10) { level += 1; dec -= 10; }
        return (level, Math.Clamp(dec, 0, 9));
    }

    private static string BuildMusicXml(
        int id, string title, string artist, int versionId, string versionName,
        int masterLevel, int masterDec, (int Level, int Dec)? reMaster)
    {
        static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? s;

        static string Note(int level, int dec, bool enabled) =>
            $"<Notes><level>{level}</level><levelDecimal>{dec}</levelDecimal>"
            + "<notesDesigner><str>tester</str></notesDesigner><notesType>0</notesType>"
            + "<musicLevelID>0</musicLevelID><maxNotes>100</maxNotes>"
            + $"<isEnable>{(enabled ? "true" : "false")}</isEnable><file><path>x.ma2</path></file></Notes>";

        var notes = new StringBuilder();
        notes.Append(Note(0, 0, false));
        notes.Append(Note(0, 0, false));
        notes.Append(Note(0, 0, false));
        notes.Append(Note(masterLevel, masterDec, true));
        if (reMaster is { } rm) notes.Append(Note(rm.Level, rm.Dec, true));
        else notes.Append(Note(0, 0, false));

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
               + "<MusicData>"
               + $"<name><id>{id}</id><str>{Esc(title)}</str></name>"
               + $"<artistName><str>{Esc(artist)}</str></artistName>"
               + "<genreName><id>101</id><str>maimai</str></genreName>"
               + $"<AddVersion><id>{versionId}</id><str>{Esc(versionName)}</str></AddVersion>"
               + "<bpm>180</bpm><version>1</version>"
               + $"<notesData>{notes}</notesData>"
               + "</MusicData>";
    }
}
