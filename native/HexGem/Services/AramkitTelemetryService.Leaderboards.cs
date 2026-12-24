using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HexGem.Models;

namespace HexGem.Services;

public sealed partial class AramkitTelemetryService
{
    internal static readonly Dictionary<string, string> DefaultArchetypeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ad"] = "AD",
        ["ap"] = "AP",
        ["bruiser"] = "战士",
        ["crit"] = "暴击",
        ["hybrid"] = "混伤",
        ["lethality"] = "穿甲",
        ["on_hit"] = "特效",
        ["tank"] = "坦克",
        ["utility"] = "功能"
    };

    private Dictionary<string, string>? _cachedArchetypeLabels;

    public async Task<Dictionary<string, string>> FetchArchetypesAsync(CancellationToken ct = default)
    {
        if (_cachedArchetypeLabels is { Count: > 0 })
            return _cachedArchetypeLabels;

        var labels = new Dictionary<string, string>(DefaultArchetypeNames, StringComparer.OrdinalIgnoreCase);

        try
        {
            await GetCachedPathsAndAugMetaAsync(ct).ConfigureAwait(false);
            string? resourcePath = _cachedAkResourcePath;
            if (string.IsNullOrWhiteSpace(resourcePath))
            {
                AramkitPaths? latest = await GetLatestAramkitPathsAsync(ct).ConfigureAwait(false);
                resourcePath = latest?.ResourcePath;
            }

            if (!string.IsNullOrWhiteSpace(resourcePath))
            {
                string url = $"{AramkitCdnBase}/{resourcePath.Trim('/')}/zh-CN/resources/archetypes.json";
                using JsonDocument? doc = await SafeFetchJsonAsync(url, ct).ConfigureAwait(false);
                if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            string? v = prop.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(v)) labels[prop.Name] = v!;
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.Object)
                        {
                            string? name = JsonStr(prop.Value, "name") ?? JsonStr(prop.Value, "label");
                            if (!string.IsNullOrWhiteSpace(name)) labels[prop.Name] = name!;
                        }
                    }
                }
            }
        }
        catch { }

        _cachedArchetypeLabels = labels;
        return labels;
    }

    public async Task<AramkitLeaderboardsSnapshot?> FetchLeaderboardsSnapshotAsync(
        IReadOnlyList<ChampionCatalogEntry> champions,
        IReadOnlyDictionary<string, ItemCatalogEntry> itemsCatalog,
        Func<string?, string?, string?, string?> itemIconResolver,
        Func<string?, string?, string?, string?> augmentIconResolver,
        CancellationToken ct = default)
    {
        var pathsAndMeta = await GetCachedPathsAndAugMetaAsync(ct).ConfigureAwait(false);
        if (pathsAndMeta is null) return null;

        var (baseStatsUrl, augMeta) = pathsAndMeta.Value;
        if (string.IsNullOrWhiteSpace(baseStatsUrl)) return null;

        AramkitPaths? latest = null;
        try { latest = await GetLatestAramkitPathsAsync(ct).ConfigureAwait(false); } catch { }

        Task<JsonDocument?> champTask = SafeFetchJsonAsync($"{baseStatsUrl}/champion-rankings.json", ct);
        Task<JsonDocument?> augTask = SafeFetchJsonAsync($"{baseStatsUrl}/augment-rankings.json", ct);
        Task<JsonDocument?> itemTask = SafeFetchJsonAsync($"{baseStatsUrl}/item-rankings.json", ct);
        Task<JsonDocument?> funTask = SafeFetchJsonAsync($"{baseStatsUrl}/fun-stats.json", ct);

        await Task.WhenAll(champTask, augTask, itemTask, funTask).ConfigureAwait(false);

        using JsonDocument? champDoc = champTask.Result;
        using JsonDocument? augDoc = augTask.Result;
        using JsonDocument? itemDoc = itemTask.Result;
        using JsonDocument? funDoc = funTask.Result;

        var champByKey = new Dictionary<int, ChampionCatalogEntry>();
        foreach (ChampionCatalogEntry c in champions)
        {
            if (c is not null) champByKey[c.Key] = c;
        }

        return new AramkitLeaderboardsSnapshot
        {
            FetchedAtUtc = DateTime.UtcNow,
            Version = latest?.Version ?? string.Empty,
            DataDate = latest?.DataDate ?? string.Empty,
            Champions = ParseChampionRankings(champDoc, champByKey),
            Augments = ParseAugmentRankings(augDoc, augMeta, augmentIconResolver),
            Items = ParseItemRankings(itemDoc, itemsCatalog, itemIconResolver),
            FunBoards = ParseFunBoards(funDoc, champByKey, augMeta, augmentIconResolver)
        };
    }

    internal static List<AramkitChampionRankEntry> ParseChampionRankings(
        JsonDocument? doc,
        Dictionary<int, ChampionCatalogEntry> champByKey)
    {
        var list = new List<AramkitChampionRankEntry>();
        if (doc is null) return list;

        JsonElement root = doc.RootElement;
        JsonElement arr;
        if (root.ValueKind == JsonValueKind.Array)
            arr = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("rows", out JsonElement rows) && rows.ValueKind == JsonValueKind.Array)
            arr = rows;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("champions", out JsonElement champs) && champs.ValueKind == JsonValueKind.Array)
            arr = champs;
        else
            return list;

        int fallbackRank = 0;
        foreach (JsonElement el in arr.EnumerateArray())
        {
            fallbackRank++;
            int key = JsonInt(el, "id") ?? JsonInt(el, "championKey") ?? JsonInt(el, "championId") ?? 0;
            if (key <= 0) continue;
            champByKey.TryGetValue(key, out ChampionCatalogEntry? cat);

            var roles = cat?.Tags is { Count: > 0 } ? new List<string>(cat.Tags) : new List<string>();
            if (roles.Count == 0 && el.TryGetProperty("roles", out JsonElement rolesEl) && rolesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement r in rolesEl.EnumerateArray())
                {
                    string? s = r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(s)) roles.Add(s!);
                }
            }

            list.Add(new AramkitChampionRankEntry
            {
                ChampionKey = key,
                ChampionId = cat?.Id ?? JsonStr(el, "championId") ?? key.ToString(CultureInfo.InvariantCulture),
                Name = cat?.Name ?? JsonStr(el, "name") ?? $"#{key}",
                Title = cat?.Title ?? JsonStr(el, "title") ?? string.Empty,
                IconUrl = cat?.Icon ?? JsonStr(el, "iconUrl") ?? string.Empty,
                Roles = roles,
                Rank = JsonInt(el, "rank") ?? fallbackRank,
                Tier = JsonStr(el, "tier") ?? string.Empty,
                SampleCount = JsonInt(el, "sampleCount") ?? 0,
                WinRatePct = RoundPct(JsonDouble(el, "winRate")),
                PickRatePct = RoundPct(JsonDouble(el, "pickRate")),
                BlueWinRatePct = RoundPct(JsonDouble(el, "blueWinRate")),
                RedWinRatePct = RoundPct(JsonDouble(el, "redWinRate"))
            });
        }

        return list;
    }

    internal static List<AramkitAugmentRankDetail> ParseAugmentRankings(
        JsonDocument? doc,
        Dictionary<string, AugmentComboMetaEntry> augMeta,
        Func<string?, string?, string?, string?> augmentIconResolver)
    {
        var list = new List<AramkitAugmentRankDetail>();
        if (doc is null) return list;

        JsonElement root = doc.RootElement;
        JsonElement arr;
        if (root.ValueKind == JsonValueKind.Array)
            arr = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("all", out JsonElement allEl) && allEl.ValueKind == JsonValueKind.Array)
            arr = allEl;
        else
            return list;

        int fallbackRank = 0;
        foreach (JsonElement el in arr.EnumerateArray())
        {
            fallbackRank++;
            string id = JsonStr(el, "id") ?? JsonStr(el, "augmentId") ?? string.Empty;
            if (string.IsNullOrEmpty(id)) continue;

            augMeta.TryGetValue(id, out AugmentComboMetaEntry? meta);
            string name = meta?.Name ?? JsonStr(el, "name") ?? id;
            string rarity = meta?.Rarity ?? JsonStr(el, "rarity") ?? string.Empty;
            string summary = meta?.Summary ?? JsonStr(el, "summary") ?? string.Empty;
            string? icon = augmentIconResolver(id, name, null);

            list.Add(new AramkitAugmentRankDetail
            {
                AugmentId = id,
                Name = name,
                Rarity = rarity,
                Summary = summary,
                IconUrl = icon,
                Rank = JsonInt(el, "rank") ?? fallbackRank,
                Tier = JsonStr(el, "tier") ?? string.Empty,
                SampleCount = JsonInt(el, "sampleCount") ?? 0,
                WinRatePct = RoundPct(JsonDouble(el, "winRate")),
                PickRatePct = RoundPct(JsonDouble(el, "pickRate")),
                BlueWinRatePct = RoundPct(JsonDouble(el, "blueWinRate")),
                RedWinRatePct = RoundPct(JsonDouble(el, "redWinRate"))
            });
        }

        return list;
    }

    internal static List<AramkitItemRankEntry> ParseItemRankings(
        JsonDocument? doc,
        IReadOnlyDictionary<string, ItemCatalogEntry> itemsCatalog,
        Func<string?, string?, string?, string?> itemIconResolver)
    {
        var list = new List<AramkitItemRankEntry>();
        if (doc is null) return list;

        JsonElement root = doc.RootElement;
        JsonElement arr;
        if (root.ValueKind == JsonValueKind.Array)
            arr = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("all", out JsonElement allEl) && allEl.ValueKind == JsonValueKind.Array)
            arr = allEl;
        else
            return list;

        int fallbackRank = 0;
        foreach (JsonElement el in arr.EnumerateArray())
        {
            fallbackRank++;
            string id = JsonStr(el, "id") ?? JsonStr(el, "itemId") ?? string.Empty;
            if (string.IsNullOrEmpty(id)) continue;

            ItemCatalogEntry? cat = null;
            itemsCatalog.TryGetValue(id, out cat);
            if (cat is null && int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numId) && numId >= 10000)
                itemsCatalog.TryGetValue((numId % 10000).ToString(CultureInfo.InvariantCulture), out cat);

            string name = cat?.Name ?? JsonStr(el, "name") ?? id;
            string? icon = itemIconResolver(id, name, cat?.Icon);

            list.Add(new AramkitItemRankEntry
            {
                ItemId = id,
                Name = name,
                IconUrl = icon,
                Rank = JsonInt(el, "rank") ?? fallbackRank,
                Tier = JsonStr(el, "tier") ?? string.Empty,
                SampleCount = JsonInt(el, "sampleCount") ?? 0,
                WinRatePct = RoundPct(JsonDouble(el, "winRate")),
                PickRatePct = RoundPct(JsonDouble(el, "pickRate"))
            });
        }

        return list;
    }

    internal static List<AramkitFunBoard> ParseFunBoards(
        JsonDocument? doc,
        Dictionary<int, ChampionCatalogEntry> champByKey,
        Dictionary<string, AugmentComboMetaEntry> augMeta,
        Func<string?, string?, string?, string?> augmentIconResolver)
    {
        var boards = new List<AramkitFunBoard>();
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return boards;
        JsonElement root = doc.RootElement;

        AddBoard(root, "hiddenGems", "黑马宝藏", "低选取率但胜率亮眼的隐藏英雄", "胜率",
            rows => ParseHeroMetricRows(rows, champByKey, r => (Pct(JsonDouble(r, "winRate")), $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "augmentSoulmates", "灵魂海克斯组合", "协同效应最强的海克斯黄金搭档", "组合胜率",
            rows => ParseAugmentSoulmateRows(rows, augMeta, augmentIconResolver),
            boards);

        AddBoard(root, "damageKings", "输出天花板", "场均对英雄伤害最高英雄榜", "对英雄伤害",
            rows => ParseHeroMetricRows(rows, champByKey, r => (FmtInt(JsonDouble(r, "damageToChampions")), $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "tankKings", "前排承伤王", "场均承受与减免伤害最高英雄榜", "承伤+减免",
            rows => ParseHeroMetricRows(rows, champByKey, r => (FmtInt(JsonDouble(r, "durability")), $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "battleMedics", "团队战地医生", "场均队友治疗与护盾贡献最高", "队友续航",
            rows => ParseHeroMetricRows(rows, champByKey, r => (FmtInt(JsonDouble(r, "allySustain")), $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "multikillMagnets", "多杀收割机", "场均多杀次数最高英雄榜", "场均多杀",
            rows => ParseHeroMetricRows(rows, champByKey, r => ($"{(JsonDouble(r, "multikills") ?? 0):F2}", $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "towerBreakers", "推塔先锋", "场均防御塔伤害最高英雄榜", "对塔伤害",
            rows => ParseHeroMetricRows(rows, champByKey, r => (FmtInt(JsonDouble(r, "turretDamage")), $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "bestDuos", "最佳双排搭档", "双人同行胜率最高的英雄组合", "组合胜率",
            rows => ParseDuoRows(rows, champByKey),
            boards);

        AddBoard(root, "worstDuos", "坐牢双排避雷", "双人同行胜率最低的英雄组合", "组合胜率",
            rows => ParseDuoRows(rows, champByKey),
            boards);

        AddBoard(root, "popularTraps", "高热低胜陷阱", "热门出场但胜率明显偏低英雄", "胜率",
            rows => ParseHeroMetricRows(rows, champByKey, r => (Pct(JsonDouble(r, "winRate")), $"选取 {Pct(JsonDouble(r, "pickRate"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "shortGameSpecialists", "前期速推专精", "短时间速战对局胜率大幅领先", "速战胜率",
            rows => ParseHeroMetricRows(rows, champByKey, r => (Pct(JsonDouble(r, "winRate")), $"提升 {DeltaPct(JsonDouble(r, "delta"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "longGameSpecialists", "大后期大核", "拖入长局后胜率飙升的后期英雄", "长局胜率",
            rows => ParseHeroMetricRows(rows, champByKey, r => (Pct(JsonDouble(r, "winRate")), $"提升 {DeltaPct(JsonDouble(r, "delta"))} · {FmtSample(JsonInt(r, "sampleCount") ?? 0)}")),
            boards);

        AddBoard(root, "sideSensitive", "红蓝胜率差榜", "蓝红双方胜率差距最显著英雄", "胜率差",
            rows => ParseHeroMetricRows(rows, champByKey, r => (DeltaPct(JsonDouble(r, "delta")), $"蓝 {Pct(JsonDouble(r, "blueWinRate"))} / 红 {Pct(JsonDouble(r, "redWinRate"))}")),
            boards);

        AddBoard(root, "strongestCounters", "最强克制对位", "敌我同局压制力最强对位组合", "克制胜率",
            rows => ParseCounterRows(rows, champByKey),
            boards);

        return boards;
    }

    private static void AddBoard(
        JsonElement root,
        string key,
        string title,
        string description,
        string metricHeader,
        Func<JsonElement, List<AramkitFunRow>> rowParser,
        List<AramkitFunBoard> sink)
    {
        if (!root.TryGetProperty(key, out JsonElement sec) || sec.ValueKind != JsonValueKind.Object) return;
        if (!sec.TryGetProperty("rows", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array) return;

        List<AramkitFunRow> parsed = rowParser(rows);
        if (parsed.Count == 0) return;

        sink.Add(new AramkitFunBoard
        {
            Key = key,
            Title = title,
            Description = description,
            MetricHeader = metricHeader,
            Rows = parsed
        });
    }

    private static List<AramkitFunRow> ParseHeroMetricRows(
        JsonElement rows,
        Dictionary<int, ChampionCatalogEntry> champByKey,
        Func<JsonElement, (string Metric, string Sub)> formatter)
    {
        var list = new List<AramkitFunRow>();
        int rank = 0;
        foreach (JsonElement el in rows.EnumerateArray())
        {
            rank++;
            int champKey = JsonInt(el, "championId") ?? JsonInt(el, "id") ?? 0;
            champByKey.TryGetValue(champKey, out ChampionCatalogEntry? cat);
            (string metric, string sub) = formatter(el);
            list.Add(new AramkitFunRow
            {
                Rank = JsonInt(el, "rank") ?? rank,
                PrimaryName = cat?.Name ?? champKey.ToString(CultureInfo.InvariantCulture),
                SecondaryName = cat?.Title ?? string.Empty,
                IconUrl = cat?.Icon,
                SecondaryIconUrl = null,
                MetricText = metric,
                SubMetricText = sub,
                TargetChampionId = cat?.Id
            });
        }
        return list;
    }

    private static List<AramkitFunRow> ParseAugmentSoulmateRows(
        JsonElement rows,
        Dictionary<string, AugmentComboMetaEntry> augMeta,
        Func<string?, string?, string?, string?> augmentIconResolver)
    {
        var list = new List<AramkitFunRow>();
        int rank = 0;
        foreach (JsonElement el in rows.EnumerateArray())
        {
            rank++;
            if (!el.TryGetProperty("augmentIds", out JsonElement ids) || ids.ValueKind != JsonValueKind.Array) continue;
            var idArr = ids.EnumerateArray().ToList();
            if (idArr.Count < 2) continue;

            string idA = idArr[0].ValueKind == JsonValueKind.Number ? idArr[0].GetInt32().ToString(CultureInfo.InvariantCulture) : idArr[0].GetString() ?? string.Empty;
            string idB = idArr[1].ValueKind == JsonValueKind.Number ? idArr[1].GetInt32().ToString(CultureInfo.InvariantCulture) : idArr[1].GetString() ?? string.Empty;
            augMeta.TryGetValue(idA, out AugmentComboMetaEntry? mA);
            augMeta.TryGetValue(idB, out AugmentComboMetaEntry? mB);

            string nameA = mA?.Name ?? idA;
            string nameB = mB?.Name ?? idB;
            int n = JsonInt(el, "sampleCount") ?? 0;

            list.Add(new AramkitFunRow
            {
                Rank = JsonInt(el, "rank") ?? rank,
                PrimaryName = nameA,
                SecondaryName = nameB,
                IconUrl = augmentIconResolver(idA, nameA, null),
                SecondaryIconUrl = augmentIconResolver(idB, nameB, null),
                MetricText = Pct(JsonDouble(el, "winRate")),
                SubMetricText = $"提升 {DeltaPct(JsonDouble(el, "delta"))} · {FmtSample(n)} 场"
            });
        }
        return list;
    }

    private static List<AramkitFunRow> ParseDuoRows(JsonElement rows, Dictionary<int, ChampionCatalogEntry> champByKey)
    {
        var list = new List<AramkitFunRow>();
        int rank = 0;
        foreach (JsonElement el in rows.EnumerateArray())
        {
            rank++;
            if (!el.TryGetProperty("championIds", out JsonElement ids) || ids.ValueKind != JsonValueKind.Array) continue;
            var idArr = ids.EnumerateArray().ToList();
            if (idArr.Count < 2) continue;

            int kA = idArr[0].ValueKind == JsonValueKind.Number ? idArr[0].GetInt32() : 0;
            int kB = idArr[1].ValueKind == JsonValueKind.Number ? idArr[1].GetInt32() : 0;
            champByKey.TryGetValue(kA, out ChampionCatalogEntry? cA);
            champByKey.TryGetValue(kB, out ChampionCatalogEntry? cB);
            int n = JsonInt(el, "sampleCount") ?? 0;

            list.Add(new AramkitFunRow
            {
                Rank = JsonInt(el, "rank") ?? rank,
                PrimaryName = cA?.Name ?? kA.ToString(CultureInfo.InvariantCulture),
                SecondaryName = cB?.Name ?? kB.ToString(CultureInfo.InvariantCulture),
                IconUrl = cA?.Icon,
                SecondaryIconUrl = cB?.Icon,
                MetricText = Pct(JsonDouble(el, "winRate")),
                SubMetricText = $"差值 {DeltaPct(JsonDouble(el, "delta"))} · {FmtSample(n)} 场",
                TargetChampionId = cA?.Id
            });
        }
        return list;
    }

    private static List<AramkitFunRow> ParseCounterRows(JsonElement rows, Dictionary<int, ChampionCatalogEntry> champByKey)
    {
        var list = new List<AramkitFunRow>();
        int rank = 0;
        foreach (JsonElement el in rows.EnumerateArray())
        {
            rank++;
            int winnerKey = JsonInt(el, "winnerChampionId") ?? 0;
            int loserKey = JsonInt(el, "loserChampionId") ?? 0;
            champByKey.TryGetValue(winnerKey, out ChampionCatalogEntry? w);
            champByKey.TryGetValue(loserKey, out ChampionCatalogEntry? l);
            int n = JsonInt(el, "sampleCount") ?? 0;

            list.Add(new AramkitFunRow
            {
                Rank = JsonInt(el, "rank") ?? rank,
                PrimaryName = w?.Name ?? winnerKey.ToString(CultureInfo.InvariantCulture),
                SecondaryName = $"克制 {l?.Name ?? loserKey.ToString(CultureInfo.InvariantCulture)}",
                IconUrl = w?.Icon,
                SecondaryIconUrl = l?.Icon,
                MetricText = Pct(JsonDouble(el, "winRate")),
                SubMetricText = $"压制 {DeltaPct(JsonDouble(el, "delta"))} · {FmtSample(n)} 场",
                TargetChampionId = w?.Id
            });
        }
        return list;
    }

    private static double RoundPct(double? raw) => Math.Round((raw ?? 0d) * 100.0, 2);
    private static string Pct(double? raw) => raw.HasValue ? $"{Math.Round(raw.Value * 100.0, 2):0.00}%" : "—";
    private static string DeltaPct(double? raw) => raw.HasValue ? $"{Math.Round(raw.Value * 100.0, 2):+0.00;-0.00;0.00}%" : "—";
    private static string FmtInt(double? v) => v.HasValue ? v.Value.ToString("N0", CultureInfo.InvariantCulture) : "—";
    private static string FmtSample(int n) => n >= 10000 ? $"{n / 10000.0:F1}万" : (n >= 1000 ? $"{n / 1000.0:F1}k" : n.ToString(CultureInfo.InvariantCulture));

    internal static int? JsonInt(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt32(out int i) ? i : null,
            JsonValueKind.String => int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ? s : null,
            _ => null
        };
    }

    internal static double? JsonDouble(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDouble(out double d) ? d : null,
            JsonValueKind.String => double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : null,
            _ => null
        };
    }

    internal static string? JsonStr(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null
        };
    }

    internal static async Task<JsonDocument?> SafeFetchJsonAsync(string fullUrl, CancellationToken ct)
    {
        try
        {
            byte[] bytes = await Http.GetByteArrayAsync(fullUrl, ct).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0) return null;
            string text = DecodeUtf8(bytes);
            return string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
