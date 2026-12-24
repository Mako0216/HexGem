using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HexGem.Models;

namespace HexGem.Services;

public sealed partial class AramkitTelemetryService
{
    /// <summary>
    /// Checks official <c>data.aramkit.cn/data/versions.json</c> for a newer build timestamp
    /// and incrementally refreshes augment metadata, global soulmate pairs, and hero-specific
    /// augment combination tables onto <paramref name="existingBundle"/>.
    /// </summary>
    public async Task<AugmentCombosBundle?> FetchLatestAugmentCombosAsync(
        long currentBuildTimeMs,
        AugmentCombosBundle? existingBundle,
        IReadOnlyCollection<int>? championKeysToUpdate,
        CancellationToken ct)
    {
        string versionsJson = DecodeUtf8(
            await Http.GetByteArrayAsync($"{AramkitCdnBase}/data/versions.json", ct).ConfigureAwait(false));
        using var versDoc = JsonDocument.Parse(versionsJson);
        if (!versDoc.RootElement.TryGetProperty("versions", out JsonElement versionsEl) ||
            versionsEl.ValueKind != JsonValueKind.Array ||
            versionsEl.GetArrayLength() == 0)
        {
            return null;
        }

        JsonElement latest = versionsEl[0];
        long remoteBuildMs = latest.TryGetProperty("buildTimeUnixMs", out JsonElement bEl) && bEl.TryGetInt64(out long bMs)
            ? bMs
            : 0;
        if (remoteBuildMs <= currentBuildTimeMs)
            return null;

        string dataPath = latest.TryGetProperty("dataPath", out JsonElement dpEl) ? dpEl.GetString() ?? string.Empty : string.Empty;
        string resourcePath = latest.TryGetProperty("resourcePath", out JsonElement rpEl) ? rpEl.GetString() ?? string.Empty : string.Empty;
        if (string.IsNullOrWhiteSpace(dataPath))
            return null;

        string version = latest.TryGetProperty("version", out JsonElement vEl) ? vEl.GetString() ?? string.Empty : string.Empty;
        string dataDate = latest.TryGetProperty("dataDate", out JsonElement ddEl) ? ddEl.GetString() ?? string.Empty : string.Empty;

        AugmentCombosBundle result = CloneCombosBundle(existingBundle);
        result.Version = string.IsNullOrEmpty(version) ? result.Version : version;
        result.DataDate = string.IsNullOrEmpty(dataDate) ? result.DataDate : dataDate;
        result.BuildTimeUnixMs = remoteBuildMs;
        result.Source = "ARAMKit (aramkit.com)";

        string baseStatsUrl = $"{AramkitCdnBase}/{dataPath.Trim('/')}/stats/all";

        // 1. Update augment metadata + summaries
        if (!string.IsNullOrWhiteSpace(resourcePath))
        {
            try
            {
                string augUrl = $"{AramkitCdnBase}/{resourcePath.Trim('/')}/zh-CN/resources/augments.json";
                string augJson = DecodeUtf8(await Http.GetByteArrayAsync(augUrl, ct).ConfigureAwait(false));
                Dictionary<string, AugmentComboMetaEntry> parsedMeta = ParseAramkitAugmentMeta(augJson);
                if (parsedMeta.Count > 0)
                    result.Augments = parsedMeta;
            }
            catch { }
        }

        // 2. Fetch global baseline winrates & fun-stats soulmates
        Dictionary<string, double> heroBaseWr = new(StringComparer.Ordinal);
        try
        {
            string rankJson = DecodeUtf8(
                await Http.GetByteArrayAsync($"{baseStatsUrl}/champion-rankings.json", ct).ConfigureAwait(false));
            using var rankDoc = JsonDocument.Parse(rankJson);
            if (rankDoc.RootElement.TryGetProperty("rows", out JsonElement rows) && rows.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement r in rows.EnumerateArray())
                {
                    if (r.TryGetProperty("id", out JsonElement idEl) && idEl.TryGetInt32(out int cid) &&
                        r.TryGetProperty("winRate", out JsonElement wrEl) && wrEl.TryGetDouble(out double wr))
                    {
                        heroBaseWr[cid.ToString()] = Math.Round(wr * 100.0, 2);
                    }
                }
            }
        }
        catch { }

        try
        {
            string funJson = DecodeUtf8(
                await Http.GetByteArrayAsync($"{baseStatsUrl}/fun-stats.json", ct).ConfigureAwait(false));
            List<AugmentComboPair> soulmates = ParseAramkitSoulmates(funJson);
            if (soulmates.Count > 0)
                MergeGlobalCombos(result, soulmates);
        }
        catch { }

        // 3. Refresh requested active champions' augmentCombinations tables
        if (championKeysToUpdate is not null)
        {
            foreach (int champKey in championKeysToUpdate)
            {
                if (champKey <= 0) continue;
                ct.ThrowIfCancellationRequested();
                try
                {
                    string cid = champKey.ToString();
                    string url = $"{baseStatsUrl}/champion-details/{cid}.json";
                    string detailJson = DecodeUtf8(await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false));
                    double baseWr = heroBaseWr.TryGetValue(cid, out double b) ? b : 50.0;
                    List<AugmentComboPair> combos = ParseChampionDetailsCombos(detailJson, baseWr);
                    if (combos.Count > 0)
                        result.HeroCombos[cid] = combos;
                }
                catch { }
            }
        }

        return result;
    }

    private static Dictionary<string, AugmentComboMetaEntry> ParseAramkitAugmentMeta(string json)
    {
        var map = new Dictionary<string, AugmentComboMetaEntry>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
            string name = prop.Value.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
            string rarity = prop.Value.TryGetProperty("rarity", out JsonElement r) ? r.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(name)) continue;

            string summary = ExtractTooltipSummary(prop.Value);
            map[prop.Name] = new AugmentComboMetaEntry { Name = name.Trim(), Rarity = rarity, Summary = summary };
        }
        return map;
    }

    private static string ExtractTooltipSummary(JsonElement augObj)
    {
        if (!augObj.TryGetProperty("tooltip", out JsonElement tip) ||
            tip.ValueKind != JsonValueKind.Object ||
            !tip.TryGetProperty("blocks", out JsonElement blocks) ||
            blocks.ValueKind != JsonValueKind.Array)
            return string.Empty;

        var parts = new List<string>();
        foreach (JsonElement blk in blocks.EnumerateArray())
        {
            if (blk.ValueKind != JsonValueKind.Object ||
                !blk.TryGetProperty("spans", out JsonElement spans) ||
                spans.ValueKind != JsonValueKind.Array)
                continue;

            var sb = new System.Text.StringBuilder();
            foreach (JsonElement sp in spans.EnumerateArray())
            {
                if (sp.ValueKind == JsonValueKind.Object &&
                    sp.TryGetProperty("text", out JsonElement t) &&
                    t.ValueKind == JsonValueKind.String)
                {
                    sb.Append(t.GetString());
                }
            }
            if (sb.Length > 0) parts.Add(sb.ToString());
        }

        string clean = WhitespaceRegex.Replace(string.Join(" ", parts), " ").Trim();
        return clean.Length > 80 ? clean[..80] + "…" : clean;
    }

    private static List<AugmentComboPair> ParseAramkitSoulmates(string json)
    {
        var list = new List<AugmentComboPair>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("augmentSoulmates", out JsonElement soulEl) ||
            !soulEl.TryGetProperty("rows", out JsonElement rows) ||
            rows.ValueKind != JsonValueKind.Array)
            return list;

        foreach (JsonElement row in rows.EnumerateArray())
        {
            if (!TryReadPairIds(row, out string a, out string b)) continue;
            double wr = row.TryGetProperty("winRate", out JsonElement wEl) && wEl.TryGetDouble(out double w) ? Math.Round(w * 100.0, 2) : 0;
            double pr = row.TryGetProperty("pickRate", out JsonElement pEl) && pEl.TryGetDouble(out double p) ? Math.Round(p * 100.0, 2) : 0;
            double delta = row.TryGetProperty("delta", out JsonElement dEl) && dEl.TryGetDouble(out double d) ? Math.Round(d * 100.0, 2) : 0;
            int n = row.TryGetProperty("sampleCount", out JsonElement nEl) && nEl.TryGetInt32(out int ni) ? ni : 0;
            list.Add(new AugmentComboPair { A = a, B = b, Wr = wr, Pr = pr, Delta = delta, N = n, Soul = true });
        }
        return list;
    }

    private static List<AugmentComboPair> ParseChampionDetailsCombos(string json, double heroBaseWrPct)
    {
        var list = new List<AugmentComboPair>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("augmentCombinations", out JsonElement combosEl) ||
            combosEl.ValueKind != JsonValueKind.Array)
            return list;

        foreach (JsonElement c in combosEl.EnumerateArray())
        {
            if (!TryReadPairIds(c, out string a, out string b)) continue;
            double wr = c.TryGetProperty("winRate", out JsonElement wEl) && wEl.TryGetDouble(out double w) ? Math.Round(w * 100.0, 2) : 0;
            double pr = c.TryGetProperty("pickRate", out JsonElement pEl) && pEl.TryGetDouble(out double p) ? Math.Round(p * 100.0, 2) : 0;
            int n = c.TryGetProperty("sampleCount", out JsonElement nEl) && nEl.TryGetInt32(out int ni) ? ni : 0;
            list.Add(new AugmentComboPair
            {
                A = a, B = b, Wr = wr, Pr = pr,
                Delta = Math.Round(wr - heroBaseWrPct, 2),
                N = n, Soul = false
            });
        }
        return list;
    }

    private static bool TryReadPairIds(JsonElement obj, out string a, out string b)
    {
        a = string.Empty;
        b = string.Empty;
        if (!obj.TryGetProperty("augmentIds", out JsonElement ids) ||
            ids.ValueKind != JsonValueKind.Array ||
            ids.GetArrayLength() < 2)
            return false;

        int id0 = ids[0].GetInt32();
        int id1 = ids[1].GetInt32();
        a = Math.Min(id0, id1).ToString();
        b = Math.Max(id0, id1).ToString();
        return id0 > 0 && id1 > 0 && id0 != id1;
    }

    private static void MergeGlobalCombos(AugmentCombosBundle bundle, List<AugmentComboPair> incoming)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < bundle.GlobalCombos.Count; i++)
        {
            AugmentComboPair p = bundle.GlobalCombos[i];
            index[$"{p.A}|{p.B}"] = i;
        }
        foreach (AugmentComboPair p in incoming)
        {
            string k = string.CompareOrdinal(p.A, p.B) <= 0 ? $"{p.A}|{p.B}" : $"{p.B}|{p.A}";
            if (index.TryGetValue(k, out int i))
                bundle.GlobalCombos[i] = p;
            else
            {
                index[k] = bundle.GlobalCombos.Count;
                bundle.GlobalCombos.Add(p);
            }
        }
    }

    private static AugmentCombosBundle CloneCombosBundle(AugmentCombosBundle? source)
    {
        var clone = new AugmentCombosBundle();
        if (source is null) return clone;

        clone.Version = source.Version;
        clone.DataDate = source.DataDate;
        clone.BuildTimeUnixMs = source.BuildTimeUnixMs;
        clone.Source = source.Source;
        clone.Augments = new Dictionary<string, AugmentComboMetaEntry>(source.Augments, StringComparer.Ordinal);
        clone.GlobalCombos = new List<AugmentComboPair>(source.GlobalCombos);
        clone.HeroCombos = new Dictionary<string, List<AugmentComboPair>>(StringComparer.Ordinal);
        foreach (var (k, v) in source.HeroCombos)
            clone.HeroCombos[k] = new List<AugmentComboPair>(v);
        return clone;
    }

    private sealed record AramkitPaths(string Version, string DataDate, long BuildTimeMs, string DataPath, string ResourcePath);

    private string? _cachedAkDataPath;
    private string? _cachedAkResourcePath;
    private Dictionary<string, AugmentComboMetaEntry>? _cachedAkAugMeta;
    private DateTime _cachedAkPathsAtUtc = DateTime.MinValue;
    private readonly SemaphoreSlim _akMetaLock = new(1, 1);

    private async Task<AramkitPaths?> GetLatestAramkitPathsAsync(CancellationToken ct)
    {
        string versionsJson = DecodeUtf8(
            await Http.GetByteArrayAsync($"{AramkitCdnBase}/data/versions.json", ct).ConfigureAwait(false));
        using var versDoc = JsonDocument.Parse(versionsJson);
        if (!versDoc.RootElement.TryGetProperty("versions", out JsonElement versionsEl) ||
            versionsEl.ValueKind != JsonValueKind.Array ||
            versionsEl.GetArrayLength() == 0)
        {
            return null;
        }

        JsonElement latest = versionsEl[0];
        long remoteBuildMs = latest.TryGetProperty("buildTimeUnixMs", out JsonElement bEl) && bEl.TryGetInt64(out long bMs) ? bMs : 0;
        string dataPath = latest.TryGetProperty("dataPath", out JsonElement dpEl) ? dpEl.GetString() ?? string.Empty : string.Empty;
        string resourcePath = latest.TryGetProperty("resourcePath", out JsonElement rpEl) ? rpEl.GetString() ?? string.Empty : string.Empty;
        string version = latest.TryGetProperty("version", out JsonElement vEl) ? vEl.GetString() ?? string.Empty : string.Empty;
        string dataDate = latest.TryGetProperty("dataDate", out JsonElement ddEl) ? ddEl.GetString() ?? string.Empty : string.Empty;

        if (string.IsNullOrWhiteSpace(dataPath) || string.IsNullOrWhiteSpace(resourcePath))
            return null;

        return new AramkitPaths(version, dataDate, remoteBuildMs, dataPath, resourcePath);
    }

    private async Task<(string BaseStatsUrl, Dictionary<string, AugmentComboMetaEntry> AugMeta)?> GetCachedPathsAndAugMetaAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_cachedAkDataPath) &&
            _cachedAkAugMeta is { Count: > 0 } cachedMeta &&
            DateTime.UtcNow - _cachedAkPathsAtUtc < TimeSpan.FromMinutes(10))
        {
            return ($"{AramkitCdnBase}/{_cachedAkDataPath.Trim('/')}/stats/all", cachedMeta);
        }

        await _akMetaLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(_cachedAkDataPath) &&
                _cachedAkAugMeta is { Count: > 0 } againMeta &&
                DateTime.UtcNow - _cachedAkPathsAtUtc < TimeSpan.FromMinutes(10))
            {
                return ($"{AramkitCdnBase}/{_cachedAkDataPath.Trim('/')}/stats/all", againMeta);
            }

            AramkitPaths? paths = await GetLatestAramkitPathsAsync(ct).ConfigureAwait(false);
            if (paths is null) return null;

            string augUrl = $"{AramkitCdnBase}/{paths.ResourcePath.Trim('/')}/zh-CN/resources/augments.json";
            string augJson = DecodeUtf8(await Http.GetByteArrayAsync(augUrl, ct).ConfigureAwait(false));
            Dictionary<string, AugmentComboMetaEntry> parsedMeta = ParseAramkitAugmentMeta(augJson);

            _cachedAkDataPath = paths.DataPath;
            _cachedAkResourcePath = paths.ResourcePath;
            _cachedAkAugMeta = parsedMeta;
            _cachedAkPathsAtUtc = DateTime.UtcNow;

            return ($"{AramkitCdnBase}/{paths.DataPath.Trim('/')}/stats/all", parsedMeta);
        }
        finally
        {
            _akMetaLock.Release();
        }
    }

    /// <summary>
    /// Fetches official ARAMKit global augment rankings (<c>augment-rankings.json</c> -> <c>.all</c>)
    /// to fill any global winrate/pickrate/tier gaps (including skill-targeting augments).
    /// </summary>
    public async Task<IReadOnlyList<AramkitGlobalAugmentStat>> FetchGlobalAugmentRankingsAsync(CancellationToken ct)
    {
        var metaCtx = await GetCachedPathsAndAugMetaAsync(ct).ConfigureAwait(false);
        if (metaCtx is null) return Array.Empty<AramkitGlobalAugmentStat>();

        var (baseStatsUrl, augMeta) = metaCtx.Value;
        string json = DecodeUtf8(
            await Http.GetByteArrayAsync($"{baseStatsUrl}/augment-rankings.json", ct).ConfigureAwait(false));

        var list = new List<AramkitGlobalAugmentStat>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("all", out JsonElement allEl) ||
            allEl.ValueKind != JsonValueKind.Array)
            return list;

        foreach (JsonElement item in allEl.EnumerateArray())
        {
            string id = item.TryGetProperty("id", out JsonElement idEl)
                ? (idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32().ToString() : idEl.GetString() ?? string.Empty)
                : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;

            if (!augMeta.TryGetValue(id, out AugmentComboMetaEntry? meta) || string.IsNullOrWhiteSpace(meta.Name))
                continue;

            double wr = item.TryGetProperty("winRate", out JsonElement wEl) && wEl.TryGetDouble(out double wVal) ? wVal * 100.0 : 0.0;
            double pr = item.TryGetProperty("pickRate", out JsonElement pEl) && pEl.TryGetDouble(out double pVal) ? pVal * 100.0 : 0.0;
            string? tier = item.TryGetProperty("tier", out JsonElement tEl) ? tEl.GetString() : null;
            if (wr <= 0.0) continue;

            list.Add(new AramkitGlobalAugmentStat(
                AugmentId: id,
                Name: meta.Name.Trim(),
                WinRateText: $"{wr:F1}%",
                PickRateText: pr > 0 ? $"{pr:F1}%" : null,
                Tier: string.IsNullOrWhiteSpace(tier) ? null : tier));
        }

        return list;
    }

    /// <summary>
    /// Fetches official ARAMKit hero-specific <c>champion-details/{championKey}.json</c> augment telemetry
    /// (<c>augments.all</c>) so augments missing from aramhex (e.g. 1337 or hotfixed skill augments) have real hero winrates.
    /// </summary>
    public async Task<IReadOnlyList<HeroAugmentStatEntry>> FetchChampionAllAugmentsAsync(int championKey, CancellationToken ct)
    {
        if (championKey <= 0) return Array.Empty<HeroAugmentStatEntry>();

        var metaCtx = await GetCachedPathsAndAugMetaAsync(ct).ConfigureAwait(false);
        if (metaCtx is null) return Array.Empty<HeroAugmentStatEntry>();

        var (baseStatsUrl, augMeta) = metaCtx.Value;
        string url = $"{baseStatsUrl}/champion-details/{championKey}.json";
        string json = DecodeUtf8(await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false));

        return ParseAramkitChampionAllAugments(json, augMeta);
    }

    internal static List<HeroAugmentStatEntry> ParseAramkitChampionAllAugments(
        string detailJson,
        IReadOnlyDictionary<string, AugmentComboMetaEntry> augMeta)
    {
        var list = new List<HeroAugmentStatEntry>();
        using var doc = JsonDocument.Parse(detailJson);
        if (!doc.RootElement.TryGetProperty("augments", out JsonElement augsEl) ||
            augsEl.ValueKind != JsonValueKind.Object ||
            !augsEl.TryGetProperty("all", out JsonElement allEl) ||
            allEl.ValueKind != JsonValueKind.Array)
            return list;

        foreach (JsonElement item in allEl.EnumerateArray())
        {
            string id = item.TryGetProperty("id", out JsonElement idEl)
                ? (idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32().ToString() : idEl.GetString() ?? string.Empty)
                : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;

            if (!augMeta.TryGetValue(id, out AugmentComboMetaEntry? meta) || string.IsNullOrWhiteSpace(meta.Name))
                continue;

            double wrPct = item.TryGetProperty("winRate", out JsonElement wEl) && wEl.TryGetDouble(out double w) ? Math.Round(w * 100.0, 2) : 0.0;
            double prPct = item.TryGetProperty("pickRate", out JsonElement pEl) && pEl.TryGetDouble(out double p) ? Math.Round(p * 100.0, 2) : 0.0;
            int games = item.TryGetProperty("sampleCount", out JsonElement nEl) && nEl.TryGetInt32(out int n) ? n : 0;
            if (wrPct <= 0.0 || games <= 0) continue;

            list.Add(new HeroAugmentStatEntry(
                AugmentId: id,
                AugmentName: meta.Name.Trim(),
                Rarity: string.IsNullOrWhiteSpace(meta.Rarity) ? null : meta.Rarity,
                WinRatePct: wrPct,
                PickRatePct: prPct,
                Games: games,
                IsLowSample: games < 200));
        }

        return list;
    }
}
