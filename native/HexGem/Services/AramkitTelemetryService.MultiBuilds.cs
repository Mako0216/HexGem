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
    public static List<HeroBuildStrategy> ParseHeroBuildStrategies(
        string? detailJson,
        AramkitHeroGuide? editorialGuide,
        IReadOnlyDictionary<string, string>? archetypeLabels = null)
    {
        var result = new List<HeroBuildStrategy>();

        if (editorialGuide?.Build?.CoreItems is { Count: > 0 } editorialCore)
        {
            result.Add(new HeroBuildStrategy
            {
                StrategyId = "aramkit-default",
                ArchetypeKey = "default",
                Name = "常规推荐 · 主源",
                BadgeText = "ARAMKit 推荐",
                SkillOrder = editorialGuide.Build.SkillOrder ?? string.Empty,
                WinRatePct = ParsePct(editorialGuide.Header?.WinRate),
                PickRatePct = ParsePct(editorialGuide.Header?.PickRate),
                SampleCount = 0,
                StarterItemIds = ExtractItemIds(editorialGuide.Telemetry?.StartingItems),
                CoreItemIds = ExtractItemIds(editorialCore),
                AlternativeItemIds = ExtractItemIds(editorialGuide.Build.AlternativeItems),
                IsEditorialDefault = true
            });
        }

        if (string.IsNullOrWhiteSpace(detailJson))
            return result;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(detailJson);
        }
        catch (JsonException)
        {
            return result;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return result;

            string defaultSkillOrder = string.Empty;
            if (root.TryGetProperty("skills", out JsonElement skillsEl) && skillsEl.ValueKind == JsonValueKind.Array)
            {
                double bestPick = double.NegativeInfinity;
                string? bestOrder = null;
                foreach (JsonElement s in skillsEl.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Object) continue;
                    string? order = JsonStr(s, "order");
                    if (string.IsNullOrWhiteSpace(order)) continue;
                    double pick = JsonDouble(s, "pickRate") ?? 0d;
                    if (pick > bestPick)
                    {
                        bestPick = pick;
                        bestOrder = order;
                    }
                }
                if (!string.IsNullOrWhiteSpace(bestOrder))
                    defaultSkillOrder = bestOrder!;
            }

            if (string.IsNullOrWhiteSpace(defaultSkillOrder))
                defaultSkillOrder = editorialGuide?.Build?.SkillOrder ?? string.Empty;

            if (!root.TryGetProperty("builds", out JsonElement buildsEl) || buildsEl.ValueKind != JsonValueKind.Object ||
                !buildsEl.TryGetProperty("filtered", out JsonElement filteredEl) || filteredEl.ValueKind != JsonValueKind.Object ||
                !filteredEl.TryGetProperty("archetypes", out JsonElement archetypesEl) || archetypesEl.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            IReadOnlyDictionary<string, string> labels = archetypeLabels ?? DefaultArchetypeNames;
            var parsed = new List<HeroBuildStrategy>();

            foreach (JsonElement arch in archetypesEl.EnumerateArray())
            {
                if (arch.ValueKind != JsonValueKind.Object) continue;
                string? key = JsonStr(arch, "key");
                if (string.IsNullOrWhiteSpace(key)) continue;

                double winRate = JsonDouble(arch, "winRate") ?? 0d;
                double pickRate = JsonDouble(arch, "pickRate") ?? 0d;
                int sampleCount = JsonInt(arch, "sampleCount") ?? 0;

                var coreIds = new List<string>();
                var altIds = new List<string>();
                var starterIds = new List<string>();

                JsonElement? profileEl = null;
                if (arch.TryGetProperty("profiles", out JsonElement profilesEl) && profilesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement p in profilesEl.EnumerateArray())
                    {
                        if (p.ValueKind == JsonValueKind.Object) { profileEl = p; break; }
                    }
                }

                bool routesHandled = false;
                if (profileEl.HasValue)
                {
                    JsonElement profile = profileEl.Value;
                    JsonElement? routeEl = null;
                    if (profile.TryGetProperty("routes", out JsonElement routesEl) && routesEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement r in routesEl.EnumerateArray())
                        {
                            if (r.ValueKind == JsonValueKind.Object) { routeEl = r; break; }
                        }
                    }

                    if (routeEl.HasValue)
                    {
                        JsonElement route = routeEl.Value;
                        routesHandled = true;

                        if (route.TryGetProperty("starters", out JsonElement startersEl) && startersEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement st in startersEl.EnumerateArray())
                            {
                                if (st.ValueKind != JsonValueKind.Object) continue;
                                if (st.TryGetProperty("items", out JsonElement itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (JsonElement it in itemsEl.EnumerateArray())
                                    {
                                        string? id = ExtractItemIdFromElement(it);
                                        if (id is not null && !starterIds.Contains(id)) starterIds.Add(id);
                                    }
                                }
                                break;
                            }
                        }

                        if (route.TryGetProperty("purchaseOrder", out JsonElement poEl) && poEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement it in poEl.EnumerateArray())
                            {
                                if (coreIds.Count >= 6) break;
                                string? id = ExtractItemIdFromElement(it);
                                if (id is not null && !coreIds.Contains(id)) coreIds.Add(id);
                            }
                        }

                        if (coreIds.Count < 6 && route.TryGetProperty("boots", out JsonElement bootsEl) && bootsEl.ValueKind == JsonValueKind.Array)
                        {
                            string? bestBootId = null;
                            double bestBootPick = double.NegativeInfinity;
                            string? fallbackBootId = null;
                            double fallbackBootPick = double.NegativeInfinity;

                            foreach (JsonElement b in bootsEl.EnumerateArray())
                            {
                                if (b.ValueKind != JsonValueKind.Object) continue;
                                if (!b.TryGetProperty("item", out JsonElement itemEl) || itemEl.ValueKind != JsonValueKind.Object) continue;
                                string? id = ExtractItemIdFromElement(itemEl);
                                if (id is null) continue;
                                double pick = JsonDouble(b, "pickRate") ?? 0d;
                                if (pick >= 0.04 && pick > bestBootPick) { bestBootPick = pick; bestBootId = id; }
                                if (pick >= 0.02 && pick > fallbackBootPick) { fallbackBootPick = pick; fallbackBootId = id; }
                            }

                            string? chosenBoot = bestBootId ?? fallbackBootId;
                            if (chosenBoot is not null && !coreIds.Contains(chosenBoot)) coreIds.Add(chosenBoot);
                        }

                        if (route.TryGetProperty("laterItems", out JsonElement laterEl) && laterEl.ValueKind == JsonValueKind.Array)
                        {
                            var laterIds = new List<string>();
                            foreach (JsonElement li in laterEl.EnumerateArray())
                            {
                                if (li.ValueKind != JsonValueKind.Object) continue;
                                if (!li.TryGetProperty("item", out JsonElement itemEl) || itemEl.ValueKind != JsonValueKind.Object) continue;
                                string? id = ExtractItemIdFromElement(itemEl);
                                if (id is not null && !laterIds.Contains(id)) laterIds.Add(id);
                            }

                            foreach (string id in laterIds)
                            {
                                if (coreIds.Count >= 6) break;
                                if (!coreIds.Contains(id)) coreIds.Add(id);
                            }

                            foreach (string id in laterIds)
                            {
                                if (altIds.Count >= 8) break;
                                if (!coreIds.Contains(id) && !altIds.Contains(id)) altIds.Add(id);
                            }
                        }
                    }

                    if (!routesHandled && profile.TryGetProperty("itemSet", out JsonElement itemSetEl) && itemSetEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement it in itemSetEl.EnumerateArray())
                        {
                            if (coreIds.Count >= 6) break;
                            string? id = ExtractItemIdFromElement(it);
                            if (id is not null && !coreIds.Contains(id)) coreIds.Add(id);
                        }
                    }
                }

                string displayName = FormatArchetypeName(key!, labels);
                double wrPct = Math.Round(winRate * 100d, 2);
                double prPct = Math.Round(pickRate * 100d, 2);

                parsed.Add(new HeroBuildStrategy
                {
                    StrategyId = $"archetype:{key}",
                    ArchetypeKey = key!,
                    Name = displayName,
                    BadgeText = $"胜 {wrPct:F1}% · 选 {prPct:F1}%",
                    SkillOrder = defaultSkillOrder,
                    WinRatePct = wrPct,
                    PickRatePct = prPct,
                    SampleCount = sampleCount,
                    StarterItemIds = starterIds,
                    CoreItemIds = coreIds,
                    AlternativeItemIds = altIds,
                    IsEditorialDefault = false
                });
            }

            parsed.Sort((a, b) => b.SampleCount.CompareTo(a.SampleCount));
            result.AddRange(parsed);
        }

        return result;
    }

    public async Task<List<HeroBuildStrategy>> FetchHeroBuildStrategiesAsync(
        int championKey,
        AramkitHeroGuide? editorialGuide,
        CancellationToken ct = default)
    {
        var metaCtx = await GetCachedPathsAndAugMetaAsync(ct).ConfigureAwait(false);
        if (metaCtx is null || string.IsNullOrWhiteSpace(metaCtx.Value.BaseStatsUrl))
            return ParseHeroBuildStrategies(null, editorialGuide, null);

        string url = $"{metaCtx.Value.BaseStatsUrl.TrimEnd('/')}/champion-details/{championKey}.json";
        string? detailJson = null;
        try
        {
            byte[] bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            detailJson = DecodeUtf8(bytes);
        }
        catch (OperationCanceledException) { throw; }
        catch { detailJson = null; }

        Dictionary<string, string> archetypeLabels = await FetchArchetypesAsync(ct).ConfigureAwait(false);
        return ParseHeroBuildStrategies(detailJson, editorialGuide, archetypeLabels);
    }

    private static List<string> ExtractItemIds(List<AramkitItem>? items)
    {
        var list = new List<string>();
        if (items is null) return list;
        foreach (AramkitItem it in items)
        {
            if (it is null) continue;
            if (!string.IsNullOrWhiteSpace(it.Id) &&
                int.TryParse(it.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) &&
                n > 0)
            {
                string s = n.ToString(CultureInfo.InvariantCulture);
                if (!list.Contains(s)) list.Add(s);
            }
            else if (!string.IsNullOrWhiteSpace(it.Name))
            {
                string fallback = $"name:{it.Name.Trim()}";
                if (!list.Contains(fallback)) list.Add(fallback);
            }
        }
        return list;
    }

    private static string? ExtractItemIdFromElement(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int direct) && direct > 0)
            return direct.ToString(CultureInfo.InvariantCulture);

        if (el.ValueKind != JsonValueKind.Object) return null;
        int? id = JsonInt(el, "id");
        return id is > 0 ? id.Value.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static double ParsePct(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0d;
        string trimmed = s.Trim().TrimEnd('%', ' ');
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            ? Math.Round(v, 2)
            : 0d;
    }

    private static string FormatArchetypeName(string key, IReadOnlyDictionary<string, string>? labels)
    {
        if (string.Equals(key, "ad", StringComparison.OrdinalIgnoreCase)) return "AD 输出流";
        if (string.Equals(key, "ap", StringComparison.OrdinalIgnoreCase)) return "AP 法师流";

        string label = key;
        if (labels is not null && labels.TryGetValue(key, out string? lbl) && !string.IsNullOrWhiteSpace(lbl))
            label = lbl!;

        return label.EndsWith("流", StringComparison.Ordinal) ? label : label + "流";
    }
}
