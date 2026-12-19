using System.Text.Json;
using MaiDeck.Models;

namespace MaiDeck.Services;

/// <summary>
/// Orchestrates reading an Aime card's game data:
///   local DEVICE\aime.txt access code + Aqua Net card list / playerInfo / profile export /
///   statistic / playlog detail. Statistics and recent plays are best-effort extras.
/// Authentication failures propagate as <see cref="AquaNetException"/> (NOT_LOGGED_IN) so the
/// UI can send the user back to login.
/// </summary>
public static class AimeDataService
{
    public static async Task<AimeSnapshot> LoadAsync(
        AquaNetClient client,
        string token,
        GamePaths paths,
        Catalog? catalog,
        AimeCardReadResult? cardReadOverride = null,
        CancellationToken ct = default)
    {
        var cardRead = cardReadOverride ?? AimeCardFile.Read(paths);

        var cardsTask = client.GetCardsAsync(token, ct);
        var infoTask = client.GetProfileAsync(token, ct);
        var exportTask = client.GetProfileExportAsync(token, ct);
        await Task.WhenAll(cardsTask, infoTask, exportTask).ConfigureAwait(false);

        var cards = await cardsTask.ConfigureAwait(false);
        var info = await infoTask.ConfigureAwait(false);
        var export = await exportTask.ConfigureAwait(false);

        var warnings = new List<string>();
        JsonElement? stats = null;
        try
        {
            stats = await client.GetStatisticsAsync(token, ct).ConfigureAwait(false);
        }
        catch (AquaNetException ex) when (ex.Code != "NOT_LOGGED_IN")
        {
            warnings.Add("游玩统计读取失败：" + ex.Message);
        }

        JsonElement? plays = null;
        try
        {
            plays = await client.GetPlayLogDetailsAsync(token, 0, 20, ct).ConfigureAwait(false);
        }
        catch (AquaNetException ex) when (ex.Code != "NOT_LOGGED_IN")
        {
            warnings.Add("最近游玩记录读取失败：" + ex.Message);
        }

        return AimeDataMapper.Build(cards, cardRead, info, export, stats, plays, catalog, DateTimeOffset.Now, warnings);
    }
}
