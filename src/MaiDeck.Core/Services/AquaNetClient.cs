using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>
/// A user-presentable Aqua Net failure.
/// <para><see cref="Code"/>: <c>AUTH_FAILED</c>, <c>NOT_LOGGED_IN</c>, <c>AQUA_NET_ERROR</c> or <c>BAD_RESPONSE</c>.</para>
/// <para><see cref="HttpStatus"/>: suggested HTTP status for MaiDeck's own JSON response
/// (401 for auth problems, 502 for upstream/format problems).</para>
/// <para><see cref="Exception.Message"/> is a short Chinese message safe to show to the user.</para>
/// </summary>
public class AquaNetException : Exception
{
    public string Code { get; }
    public int HttpStatus { get; }
    public string? Detail { get; }

    public AquaNetException(string code, string message, int httpStatus = 502, string? detail = null)
        : base(message)
    {
        Code = code;
        HttpStatus = httpStatus;
        Detail = detail;
    }
}

/// <summary>
/// Small synchronous-style async client for the Aqua Net HTTP API
/// (<c>https://api.my-aqua.cn</c>) used by the JP 1.71 simulator.
/// Only the BCL is used.  Pass a custom <see cref="HttpMessageHandler"/> in tests.
/// </summary>
public class AquaNetClient
{
    public const string DefaultApiBase = "https://api.my-aqua.cn";
    public const string AssetsHost = "https://static.msm.moe/";
    public const string GameVersionLabel = "1.71";
    public const string UserAgent = "MaiDeck/1.0";

    private const string LoginPath = "/api/prelogin/auth/email";
    private const string PlayerInfoPath = "/api/game/mai2/playerInfo";
    private const string RatingPath = "/api/game/mai2/rating";
    private const string PlaylogListPath = "/api/game/mai2/playlog/list";
    private const string PlaylogDetailListPath = "/api/game/mai2/playlog/listDetail";
    private const string ProfileExportPath = "/api/game/mai2/profile/export";
    private const string StatisticPath = "/api/game/mai2/statistic";
    private const string CardListPath = "/api/card/list";
    private const string CardSetMasterPath = "/api/card/set";
    private const string CardBindPath = "/api/card/bind";

    private static readonly Regex TagRegex = new("<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly string[] ProfileKeys =
    {
        "userName", "username", "playerName", "player_name", "playerRating", "player_rating",
        "highestRating", "highest_rating", "playCount", "play_count", "iconId", "icon_id",
    };

    private readonly HttpClient _http;
    private readonly string _apiBase;
    private readonly TimeSpan _requestTimeout;

    /// <summary>Effective API base (never has a trailing slash).</summary>
    public string ApiBase => _apiBase;

    /// <summary>Per-request timeout.</summary>
    public TimeSpan RequestTimeout => _requestTimeout;

    /// <summary>
    /// Create a client.  When <paramref name="apiBase"/> is the default value, the
    /// <c>MAIDECK_AQUA_API</c> environment variable (when set) overrides it, mirroring the
    /// documented configuration contract.  An explicit non-default base is used verbatim.
    /// </summary>
    public AquaNetClient(string apiBase = DefaultApiBase, int timeoutSeconds = 15, HttpMessageHandler? handler = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(apiBase) ? DefaultApiBase : apiBase.Trim();
        if (string.Equals(baseUrl, DefaultApiBase, StringComparison.OrdinalIgnoreCase))
        {
            var env = Environment.GetEnvironmentVariable("MAIDECK_AQUA_API");
            if (!string.IsNullOrWhiteSpace(env)) baseUrl = env.Trim();
        }
        _apiBase = baseUrl.TrimEnd('/');
        if (_apiBase.Length == 0) _apiBase = DefaultApiBase;
        _requestTimeout = TimeSpan.FromSeconds(timeoutSeconds > 0 ? timeoutSeconds : 15);
        _http = handler is not null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
    }

    // ------------------------------------------------------------------ public API

    /// <summary>
    /// Log in with email + password (<c>POST /api/prelogin/auth/email</c>).
    /// Any authentication problem raises <see cref="AquaNetException"/> with
    /// <c>Code = "AUTH_FAILED"</c> and <c>HttpStatus = 401</c>; network/format problems raise
    /// <c>AQUA_NET_ERROR</c> / <c>BAD_RESPONSE</c> (502).
    /// </summary>
    public async Task<AquaLoginResult> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        email = (email ?? "").Trim();
        if (email.Length == 0) throw new AquaNetException("AUTH_FAILED", "请输入邮箱", 400);
        if (string.IsNullOrEmpty(password)) throw new AquaNetException("AUTH_FAILED", "请输入密码", 400);

        var requestJson = JsonSerializer.Serialize(new { email, password });
        var (status, body) = await SendAsync(HttpMethod.Post, LoginPath, null, requestJson, null, ct).ConfigureAwait(false);
        var rootOpt = ParseJson(body);

        if (status >= 400)
        {
            var serverMsg = rootOpt is { } errRoot ? ExtractMessage(errRoot) : "";
            if (status is 400 or 401 or 403 or 422)
                throw new AquaNetException("AUTH_FAILED", FriendlyLoginMessage(status, serverMsg), 401);
            if (status == 429)
                throw new AquaNetException("AQUA_NET_ERROR", "登录请求过于频繁，请稍后再试", 502);
            if (status >= 500)
                throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 服务暂时不可用（HTTP {status}），请稍后重试", 502);
            throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 登录接口返回异常（HTTP {status}），请稍后重试", 502);
        }
        if (rootOpt is null)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 登录返回了无法识别的数据（非 JSON），请稍后重试", 502);
        var root = rootOpt.Value;
        if (root.ValueKind != JsonValueKind.Object)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 登录返回了无法识别的数据格式，请稍后重试", 502);

        var code = EnvelopeCode(root);
        if (code is not null && code != 0 && code != 200)
        {
            var serverMsg = ExtractMessage(root);
            if (code is 400 or 401 or 403 or 422)
                throw new AquaNetException("AUTH_FAILED", FriendlyLoginMessage(code.Value, serverMsg), 401);
            if (code == 429 || code >= 500)
                throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 登录服务暂时不可用（code {code}），请稍后重试", 502);
            // Unknown business error (e.g. code 1001 "wrong password"): treat as auth failure.
            throw new AquaNetException("AUTH_FAILED", FriendlyLoginMessage(401, serverMsg), 401);
        }

        string? token = null;
        string? username = null;
        var roles = new List<JsonElement>();
        var permissions = new List<JsonElement>();

        if (TryValue(root, "data", out var data))
        {
            if (data.ValueKind == JsonValueKind.Object)
            {
                token = GetString(data, "token", "accessToken", "access_token", "jwt", "idToken", "id_token");
                username = GetString(data, "username", "userName", "name", "nickname", "displayName", "display_name");
                if (username is null && TryValue(data, "user", out var userEl) && userEl.ValueKind == JsonValueKind.Object)
                    username = GetString(userEl, "username", "userName", "name", "nickname");
                if (TryGetArray(data, out var rolesEl, "roles", "role", "authorities")) roles = ToList(rolesEl);
                if (TryGetArray(data, out var permsEl, "permissions", "permission", "perms")) permissions = ToList(permsEl);
                if (permissions.Count == 0 && TryGetArray(data, out var authEl, "authorities")) permissions = ToList(authEl);
            }
            else if (data.ValueKind == JsonValueKind.String)
            {
                token = data.GetString()?.Trim();
                if (string.IsNullOrEmpty(token)) token = null;
            }
        }

        // Tolerate deployments that return the token at the top level and/or omit the data wrapper.
        if (token is null) token = GetString(root, "token", "accessToken", "access_token", "jwt", "idToken", "id_token");
        if (username is null) username = GetString(root, "username", "userName", "name", "nickname");
        if (username is null && TryValue(root, "user", out var topUser) && topUser.ValueKind == JsonValueKind.Object)
            username = GetString(topUser, "username", "userName", "name", "nickname");
        if (roles.Count == 0 && TryGetArray(root, out var topRoles, "roles")) roles = ToList(topRoles);
        if (permissions.Count == 0 && TryGetArray(root, out var topPerms, "permissions")) permissions = ToList(topPerms);

        if (string.IsNullOrEmpty(token))
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 登录响应中缺少 token，请稍后重试", 502);

        return new AquaLoginResult
        {
            Token = token!,
            Username = string.IsNullOrWhiteSpace(username) ? email : username!,
            Email = email,
            Roles = roles,
            Permissions = permissions,
        };
    }

    /// <summary>
    /// Fetch <c>GET /api/game/mai2/playerInfo</c> and return its <c>data</c> object.
    /// Missing/invalid data raises <see cref="AquaNetException"/> (never a raw serializer error).
    /// </summary>
    public async Task<JsonElement> GetProfileAsync(string token, CancellationToken ct = default)
    {
        var data = await GameGetAsync(token, PlayerInfoPath, null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object || !data.EnumerateObject().Any())
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 玩家资料数据为空或格式异常，请稍后重试", 502);

        static bool HasProfileKey(JsonElement el)
        {
            foreach (var key in ProfileKeys)
                if (TryValue(el, key, out _)) return true;
            return false;
        }

        if (!HasProfileKey(data))
        {
            if (TryValue(data, "playerInfo", out var inner) && inner.ValueKind == JsonValueKind.Object)
                data = inner;
            else if (TryValue(data, "player", out var inner2) && inner2.ValueKind == JsonValueKind.Object)
                data = inner2;
        }
        if (data.ValueKind != JsonValueKind.Object || !HasProfileKey(data))
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 玩家资料缺少必要字段，请稍后重试", 502);
        return data;
    }

    /// <summary>
    /// Fetch <c>GET /api/game/mai2/rating</c> and return its <c>data</c> object
    /// (with <c>bestRatingList</c> / <c>newRatingList</c> arrays).
    /// </summary>
    public async Task<JsonElement> GetRatingAsync(string token, CancellationToken ct = default)
    {
        var data = await GameGetAsync(token, RatingPath, null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net Rating 数据为空或格式异常，请稍后重试", 502);

        static bool TryFindLists(JsonElement el, out bool hasBest, out bool hasNew, out JsonElement bestEl, out JsonElement newEl)
        {
            hasBest = TryValue(el, "bestRatingList", out bestEl)
                      || TryValue(el, "best_rating_list", out bestEl)
                      || TryValue(el, "best35", out bestEl);
            hasNew = TryValue(el, "newRatingList", out newEl)
                     || TryValue(el, "new_rating_list", out newEl)
                     || TryValue(el, "new15", out newEl);
            return hasBest || hasNew;
        }

        if (!TryFindLists(data, out var hasBest, out var hasNew, out var bestEl, out var newEl))
        {
            if (TryValue(data, "ratingData", out var inner) && inner.ValueKind == JsonValueKind.Object
                && TryFindLists(inner, out hasBest, out hasNew, out bestEl, out newEl))
            {
                data = inner;
            }
            else if (TryValue(data, "data", out var inner2) && inner2.ValueKind == JsonValueKind.Object
                     && TryFindLists(inner2, out hasBest, out hasNew, out bestEl, out newEl))
            {
                data = inner2;
            }
            else
            {
                throw new AquaNetException("BAD_RESPONSE", "Aqua Net Rating 数据缺少 bestRatingList/newRatingList，请稍后重试", 502);
            }
        }
        if (hasBest && bestEl.ValueKind != JsonValueKind.Array)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net Rating 数据格式异常（bestRatingList 不是数组），请稍后重试", 502);
        if (hasNew && newEl.ValueKind != JsonValueKind.Array)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net Rating 数据格式异常（newRatingList 不是数组），请稍后重试", 502);
        return data;
    }

    /// <summary>
    /// Optional best-effort recent play logs (<c>GET /api/game/mai2/playlog/list</c>).
    /// Returns <c>null</c> on any failure; the B50 feature does not depend on it.
    /// </summary>
    public Task<JsonElement?> GetPlayLogsAsync(string token, CancellationToken ct = default)
        => GetPlayLogsAsync(token, 0, 10, ct);

    /// <inheritdoc cref="GetPlayLogsAsync(string, CancellationToken)"/>
    public async Task<JsonElement?> GetPlayLogsAsync(string token, int page, int size, CancellationToken ct = default)
    {
        var query = $"page={page.ToString(CultureInfo.InvariantCulture)}&size={size.ToString(CultureInfo.InvariantCulture)}";
        try
        {
            var data = await GameGetAsync(token, PlaylogListPath, query, ct).ConfigureAwait(false);
            return data.ValueKind == JsonValueKind.Undefined ? null : data;
        }
        catch (AquaNetException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- Aime card / game data

    /// <summary>Fetch the Aime cards bound to the logged-in Aqua Net account (<c>GET /api/card/list</c>).</summary>
    public async Task<List<AimeCardDto>> GetCardsAsync(string token, CancellationToken ct = default)
    {
        var data = await GameGetAsync(token, CardListPath, null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Array)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回的 Aime 卡列表格式异常，请稍后重试", 502);

        var cards = new List<AimeCardDto>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var card = new AimeCardDto
            {
                RegisterTime = GetString(item, "registerTime") ?? "",
                AccessTime = GetString(item, "accessTime") ?? "",
            };
            if (TryValue(item, "id", out var idEl))
            {
                if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var id)) card.Id = id;
                else if (idEl.ValueKind == JsonValueKind.String && long.TryParse(idEl.GetString(), out var id2)) card.Id = id2;
            }
            if (TryValue(item, "isMasterCard", out var masterEl))
                card.IsMasterCard = masterEl.ValueKind == JsonValueKind.True ||
                                    (masterEl.ValueKind == JsonValueKind.String && bool.TryParse(masterEl.GetString(), out var mb) && mb);
            if (TryValue(item, "accessCodes", out var codesEl) && codesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in codesEl.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.String) continue;
                    var code = c.GetString();
                    if (!string.IsNullOrWhiteSpace(code)) card.AccessCodes.Add(code.Trim());
                }
            }
            cards.Add(card);
        }
        return cards;
    }

    /// <summary>
    /// Fetch the full game save data of the current player (<c>GET /api/game/mai2/profile/export</c>):
    /// userData, userMusicDetailList (played scores), items, characters, etc.
    /// </summary>
    public async Task<JsonElement> GetProfileExportAsync(string token, CancellationToken ct = default)
    {
        var data = await GameGetAsync(token, ProfileExportPath, null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object || !TryValue(data, "userData", out var ud) || ud.ValueKind != JsonValueKind.Object)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回的游戏存档数据缺少 userData，请稍后重试", 502);
        return data;
    }

    /// <summary>Fetch aggregated play statistics (<c>GET /api/game/mai2/statistic</c>).</summary>
    public async Task<JsonElement> GetStatisticsAsync(string token, CancellationToken ct = default)
    {
        var data = await GameGetAsync(token, StatisticPath, null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回的游玩统计格式异常，请稍后重试", 502);
        return data;
    }

    /// <summary>
    /// Fetch recent plays WITH judgement details and rating history
    /// (<c>GET /api/game/mai2/playlog/listDetail?page=0&amp;size=20</c>).
    /// </summary>
    public async Task<JsonElement> GetPlayLogDetailsAsync(string token, int page = 0, int size = 20, CancellationToken ct = default)
    {
        var query = $"page={page.ToString(CultureInfo.InvariantCulture)}&size={size.ToString(CultureInfo.InvariantCulture)}";
        var data = await GameGetAsync(token, PlaylogDetailListPath, query, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object || !TryValue(data, "content", out var content) || content.ValueKind != JsonValueKind.Array)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回的游玩记录格式异常，请稍后重试", 502);
        return data;
    }

    /// <summary>
    /// Switch the account's master card (<c>POST /api/card/set?cardId=…</c>). Aqua Net's game-data APIs
    /// always return the master card's player; the Aime page switches temporarily to read a physical
    /// card and restores the previous master afterwards.
    /// </summary>
    public async Task SetMasterCardAsync(string token, long cardId, CancellationToken ct = default)
    {
        await SendCardActionAsync(token, CardSetMasterPath, "cardId=" + cardId.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Bind a new Aime card number to the account (<c>POST /api/card/bind?accessCode=…</c>).
    /// Same action as dragging aime.txt / felica.txt onto Aqua Net's "Card" page.
    /// </summary>
    public async Task BindCardAsync(string token, string accessCode, CancellationToken ct = default)
    {
        var code = (accessCode ?? "").Trim();
        await SendCardActionAsync(token, CardBindPath, "accessCode=" + Uri.EscapeDataString(code), ct).ConfigureAwait(false);
    }

    private async Task SendCardActionAsync(string token, string path, string query, CancellationToken ct)
    {
        token = (token ?? "").Trim();
        if (token.Length == 0)
            throw new AquaNetException("NOT_LOGGED_IN", "请先登录 Aqua Net 账号", 401);

        var (status, body) = await SendAsync(HttpMethod.Post, path, token, null, query, ct).ConfigureAwait(false);
        if (status is 401 or 403)
            throw new AquaNetException("NOT_LOGGED_IN", "登录已失效，请重新登录", 401);

        var rootOpt = ParseJson(body);
        if (rootOpt is { ValueKind: JsonValueKind.Object } root)
        {
            var code = EnvelopeCode(root);
            if (code is not null && code != 0 && code != 200)
            {
                var serverMsg = CleanMessage(ExtractMessage(root));
                var message = serverMsg.Length > 0
                    ? (ContainsCjk(serverMsg) ? serverMsg : "Aqua Net 返回业务错误：" + serverMsg)
                    : $"Aqua Net 返回业务错误（code {code}）";
                throw new AquaNetException("AQUA_NET_ERROR", message, 502);
            }
        }

        if (status == 429)
            throw new AquaNetException("AQUA_NET_ERROR", "请求过于频繁，请稍后再试", 502);
        if (status >= 500)
            throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 服务暂时不可用（HTTP {status}），请稍后重试", 502);
        if (status >= 400)
            throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 接口返回异常（HTTP {status}），请稍后重试", 502);
        if (rootOpt is null)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回了无法识别的数据（非 JSON），请稍后重试", 502);
    }

    // ------------------------------------------------------------------ internals

    private async Task<(int Status, string Body)> SendAsync(
        HttpMethod method,
        string path,
        string? token,
        string? jsonBody,
        string? query,
        CancellationToken ct)
    {
        var url = _apiBase + path + (string.IsNullOrEmpty(query) ? "" : "?" + query);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.6");
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (jsonBody is not null)
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_requestTimeout);
        try
        {
            using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return (status, body ?? "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AquaNetException("AQUA_NET_ERROR", "连接 Aqua Net 超时，请检查网络后重试", 502, ex.Message);
        }
        catch (HttpRequestException ex)
        {
            var ssl = ex.InnerException is AuthenticationException
                      || ex.HttpRequestError == HttpRequestError.SecureConnectionError
                      || ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase)
                      || ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase);
            var message = ssl
                ? "与 Aqua Net 建立安全连接失败，请检查网络或系统时间后重试"
                : "无法连接 Aqua Net 服务器，请检查网络后重试";
            throw new AquaNetException("AQUA_NET_ERROR", message, 502, ex.Message);
        }
        catch (IOException ex)
        {
            throw new AquaNetException("AQUA_NET_ERROR", "与 Aqua Net 通信失败，请检查网络后重试", 502, ex.Message);
        }
        catch (SocketException ex)
        {
            throw new AquaNetException("AQUA_NET_ERROR", "无法连接 Aqua Net 服务器，请检查网络后重试", 502, ex.Message);
        }
    }

    private async Task<JsonElement> GameGetAsync(string token, string path, string? query, CancellationToken ct)
    {
        token = (token ?? "").Trim();
        if (token.Length == 0)
            throw new AquaNetException("NOT_LOGGED_IN", "请先登录 Aqua Net 账号", 401);

        var (status, body) = await SendAsync(HttpMethod.Get, path, token, null, query, ct).ConfigureAwait(false);
        if (status is 401 or 403)
            throw new AquaNetException("NOT_LOGGED_IN", "登录已失效，请重新登录", 401);
        if (status == 429)
            throw new AquaNetException("AQUA_NET_ERROR", "请求过于频繁，请稍后再试", 502);
        if (status >= 500)
            throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 服务暂时不可用（HTTP {status}），请稍后重试", 502);
        if (status >= 400)
            throw new AquaNetException("AQUA_NET_ERROR", $"Aqua Net 接口返回异常（HTTP {status}），请稍后重试", 502);

        var rootOpt = ParseJson(body);
        if (rootOpt is null)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回了无法识别的数据（非 JSON），请稍后重试", 502);
        var root = rootOpt.Value;
        if (root.ValueKind != JsonValueKind.Object)
            throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回了无法识别的数据格式，请稍后重试", 502);

        var code = EnvelopeCode(root);
        if (code is not null && code != 0 && code != 200)
        {
            if (code is 401 or 403)
                throw new AquaNetException("NOT_LOGGED_IN", "登录已失效，请重新登录", 401);
            var serverMsg = CleanMessage(ExtractMessage(root));
            string message;
            if (serverMsg.Length > 0)
                message = ContainsCjk(serverMsg) ? serverMsg : $"Aqua Net 返回业务错误：{serverMsg}";
            else
                message = $"Aqua Net 返回业务错误（code {code}），请稍后重试";
            throw new AquaNetException("AQUA_NET_ERROR", message, 502);
        }

        if (TryProp(root, "data", out var dataEl))
        {
            if (dataEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                throw new AquaNetException("BAD_RESPONSE", "Aqua Net 返回的数据为空（data 为 null），请稍后重试", 502);
            return dataEl.Clone();
        }
        // Defensive: accept a bare payload without the {"code","data"} envelope; callers validate fields.
        return root.Clone();
    }

    // ------------------------------------------------------------------ JSON helpers

    private static JsonElement? ParseJson(string? body)
    {
        if (string.IsNullOrEmpty(body)) return null;
        var text = body.TrimStart('\uFEFF').Trim();
        if (text.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryProp(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        if (obj.ValueKind != JsonValueKind.Object) return false;
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        return false;
    }

    private static bool TryValue(JsonElement obj, string name, out JsonElement value)
    {
        if (TryProp(obj, name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            return true;
        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryValue(obj, name, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
        }
        return null;
    }

    private static bool TryGetArray(JsonElement obj, out JsonElement array, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryValue(obj, name, out var v) && v.ValueKind == JsonValueKind.Array)
            {
                array = v;
                return true;
            }
        }
        array = default;
        return false;
    }

    private static List<JsonElement> ToList(JsonElement array)
    {
        var list = new List<JsonElement>();
        if (array.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in array.EnumerateArray()) list.Add(item.Clone());
        return list;
    }

    private static string CleanMessage(string? text, int limit = 160)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var cleaned = WebUtility.HtmlDecode(text);
        cleaned = TagRegex.Replace(cleaned, " ");
        cleaned = WhitespaceRegex.Replace(cleaned, " ").Trim();
        if (cleaned.Length > limit) cleaned = cleaned[..(limit - 1)].TrimEnd() + "…";
        return cleaned;
    }

    private static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
            if ((ch >= '\u3400' && ch <= '\u9fff') || (ch >= '\uf900' && ch <= '\ufaff')) return true;
        return false;
    }

    private static bool HasAny(string text, params string[] needles)
    {
        foreach (var needle in needles)
            if (text.Contains(needle, StringComparison.Ordinal)) return true;
        return false;
    }

    private static int? EnvelopeCode(JsonElement root)
    {
        if (!TryProp(root, "code", out var codeEl)) return null;
        switch (codeEl.ValueKind)
        {
            case JsonValueKind.Number:
                if (codeEl.TryGetDouble(out var d) && double.IsFinite(d) && d <= int.MaxValue && d >= int.MinValue)
                    return (int)d;
                return null;
            case JsonValueKind.String:
                var s = (codeEl.GetString() ?? "").Trim().ToLowerInvariant();
                if (s is "" or "ok" or "success" or "successful") return 0;
                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ci)) return ci;
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var cd) && double.IsFinite(cd))
                    return (int)cd;
                return -1;
            default:
                return null;
        }
    }

    private static string ExtractMessage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return "";
        var keys = new[]
        {
            "message", "msg", "error_description", "errorMessage", "error_message",
            "detail", "reason", "error",
        };
        foreach (var key in keys)
        {
            if (!TryProp(root, key, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var nestedKey in new[] { "message", "msg", "detail" })
                {
                    if (TryValue(value, nestedKey, out var nv) && nv.ValueKind == JsonValueKind.String)
                    {
                        var nested = CleanMessage(nv.GetString());
                        if (nested.Length > 0) return nested;
                    }
                }
                continue;
            }
            if (value.ValueKind == JsonValueKind.String)
            {
                var cleaned = CleanMessage(value.GetString());
                if (cleaned.Length > 0) return cleaned;
            }
        }
        return "";
    }

    private static string FriendlyLoginMessage(int? status, string? serverMsg = null)
    {
        var msg = CleanMessage(serverMsg);
        if (msg.Length > 0)
        {
            var low = msg.ToLowerInvariant();
            if (HasAny(low,
                    "email or password", "email/password", "invalid credentials", "bad credentials",
                    "incorrect password", "wrong password", "password is incorrect", "password incorrect",
                    "authentication failed", "auth failed", "login failed", "登录失败", "密码错误", "账号或密码"))
                return "邮箱或密码错误，请检查后重试";
            if (HasAny(low,
                    "user not found", "no such user", "account not found", "unknown user", "not registered",
                    "does not exist", "用户不存在", "账号不存在", "未注册"))
                return "该邮箱尚未注册 Aqua Net 账号，请检查邮箱或先前往 Aqua Net 网页注册";
            if (HasAny(low,
                    "not verified", "unverified", "verify your email", "verify email", "email verification",
                    "未验证", "未激活"))
                return "邮箱尚未验证，请先前往 Aqua Net 网页完成邮箱验证";
            if (HasAny(low, "disabled", "locked", "suspended", "banned", "blocked", "封禁", "禁用", "锁定"))
                return "账号已被禁用或锁定，请联系 Aqua Net 支持";
            if (HasAny(low, "too many", "rate limit", "try again later", "频繁", "稍后再试", "too frequent"))
                return "登录请求过于频繁，请稍后再试";
            if (low is "forbidden" or "unauthorized" or "bad request" or "error" or "fail" or "failed" or "invalid")
                msg = "";
            else if (low.Contains("invalid email", StringComparison.Ordinal)
                     || (low.Contains("email", StringComparison.Ordinal) && HasAny(low, "format", "invalid", "格式")))
                return "邮箱格式不正确，请检查后重试";
            if (msg.Length > 0)
                return ContainsCjk(msg) ? msg : $"登录失败：{msg}";
        }
        if (status == 401) return "邮箱或密码错误，请检查后重试";
        if (status == 400) return "登录失败：请检查邮箱和密码是否正确";
        if (status == 403) return "登录被拒绝（HTTP 403），账号可能被禁用或暂时无法登录，请稍后重试";
        if (status == 404) return "Aqua Net 登录接口不存在（HTTP 404），请检查 API 地址或客户端版本";
        if (status == 429) return "登录请求过于频繁，请稍后再试";
        if (status is not null && status >= 500)
            return $"Aqua Net 服务暂时不可用（HTTP {status}），请稍后重试";
        return "登录失败，请检查邮箱和密码后重试";
    }
}
