using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HexGem.Models;

namespace HexGem.Services;

/// <summary>
/// Fetches and parses public ARAMKit hero telemetry pages into structured guides.
/// </summary>
public sealed partial class AramkitTelemetryService
{
    public const string BaseUrl = "https://aramkit.cdqyfdbymn.me";
    private const string AramhexRepoBase = "https://raw.githubusercontent.com/czgreat/aramhex-data/main";
    private const string AramkitCdnBase = "https://data.aramkit.cn";
    private const string UserAgent = "HexGem/1.0 (ARAM Mayhem Desktop Assistant)";

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        return client;
    }

    public async Task<AramkitHeroGuide> FetchHeroGuideAsync(string championId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(championId))
            throw new ArgumentException("championId must not be empty.", nameof(championId));

        string slug = championId.Trim().ToLowerInvariant();
        string url = $"{BaseUrl}/heroes/{Uri.EscapeDataString(slug)}";

        using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        string html = DecodeUtf8(bytes);
        return ParseHeroPage(slug, html);
    }

    public async Task<IReadOnlyList<AramkitTierListEntry>> FetchHomeTierListAsync(CancellationToken ct)
    {
        using HttpResponseMessage response = await Http.GetAsync($"{BaseUrl}/", HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        string html = DecodeUtf8(bytes);
        return ParseHomeTierList(html);
    }

    /// <summary>
    /// Checks <c>github.com/czgreat/aramhex-data</c> (CC BY-NC 4.0) for a newer per-hero × per-augment
    /// snapshot (<c>seq &gt; currentSeq</c>) and converts its remote <c>heroes.json</c> + <c>augments.json</c>
    /// + <c>hero_augments.json</c> into a compact <see cref="HeroAugmentBundle"/>.
    /// </summary>
    public async Task<HeroAugmentBundle?> FetchLatestHeroAugmentBundleAsync(int currentSeq, CancellationToken ct)
    {
        string latestJson = DecodeUtf8(await Http.GetByteArrayAsync($"{AramhexRepoBase}/latest.json", ct).ConfigureAwait(false));
        using var latestDoc = JsonDocument.Parse(latestJson);
        JsonElement root = latestDoc.RootElement;

        int remoteSeq = root.TryGetProperty("seq", out JsonElement seqEl) && seqEl.TryGetInt32(out int s) ? s : 0;
        if (remoteSeq <= currentSeq)
            return null;

        string path = root.TryGetProperty("path", out JsonElement pathEl) ? pathEl.GetString() ?? string.Empty : string.Empty;
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string patch = root.TryGetProperty("patch", out JsonElement patchEl) ? patchEl.GetString() ?? string.Empty : string.Empty;
        string snapshotAt = root.TryGetProperty("snapshot_at", out JsonElement snapEl) ? snapEl.GetString() ?? string.Empty : string.Empty;

        string baseUrl = $"{AramhexRepoBase}/{path.Trim('/')}";
        Task<byte[]> heroesTask = Http.GetByteArrayAsync($"{baseUrl}/heroes.json", ct);
        Task<byte[]> augmentsTask = Http.GetByteArrayAsync($"{baseUrl}/augments.json", ct);
        Task<byte[]> heroAugmentsTask = Http.GetByteArrayAsync($"{baseUrl}/hero_augments.json", ct);

        await Task.WhenAll(heroesTask, augmentsTask, heroAugmentsTask).ConfigureAwait(false);

        Dictionary<string, HeroStatMetaEntry> heroes = ParseRemoteHeroes(DecodeUtf8(heroesTask.Result));
        Dictionary<string, HeroAugmentMetaEntry> augs = ParseRemoteAugments(DecodeUtf8(augmentsTask.Result));
        Dictionary<string, Dictionary<string, double[]>> heroAugments =
            ParseRemoteHeroAugments(DecodeUtf8(heroAugmentsTask.Result), heroes);

        if (heroAugments.Count == 0)
            return null;

        return new HeroAugmentBundle
        {
            Patch = patch,
            Seq = remoteSeq,
            SnapshotAt = snapshotAt,
            Source = "github.com/czgreat/aramhex-data (CC BY-NC 4.0)",
            Augments = augs,
            Heroes = heroes,
            HeroAugments = heroAugments
        };
    }

    private static Dictionary<string, HeroStatMetaEntry> ParseRemoteHeroes(string json)
    {
        var result = new Dictionary<string, HeroStatMetaEntry>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
            string name = prop.Value.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
            int games = prop.Value.TryGetProperty("games", out JsonElement g) && g.TryGetInt32(out int gi) ? gi : 0;
            double wrFrac = prop.Value.TryGetProperty("win_rate", out JsonElement w) && w.TryGetDouble(out double wd) ? wd : 0.0;
            result[prop.Name] = new HeroStatMetaEntry(name, games, Math.Round(wrFrac * 100.0, 2));
        }
        return result;
    }

    private static Dictionary<string, HeroAugmentMetaEntry> ParseRemoteAugments(string json)
    {
        var result = new Dictionary<string, HeroAugmentMetaEntry>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
            string name = prop.Value.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
            string rarity = prop.Value.TryGetProperty("rarity", out JsonElement r) ? r.GetString() ?? string.Empty : string.Empty;
            result[prop.Name] = new HeroAugmentMetaEntry(name, rarity);
        }
        return result;
    }

    private static Dictionary<string, Dictionary<string, double[]>> ParseRemoteHeroAugments(
        string json,
        IReadOnlyDictionary<string, HeroStatMetaEntry> heroes)
    {
        var result = new Dictionary<string, Dictionary<string, double[]>>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;

        foreach (JsonProperty heroProp in doc.RootElement.EnumerateObject())
        {
            if (heroProp.Value.ValueKind != JsonValueKind.Object) continue;
            double heroTotalGames = heroes.TryGetValue(heroProp.Name, out HeroStatMetaEntry? hm) && hm.Games > 0
                ? hm.Games
                : 1.0;

            var augMap = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty augProp in heroProp.Value.EnumerateObject())
            {
                if (augProp.Value.ValueKind != JsonValueKind.Object) continue;
                int games = augProp.Value.TryGetProperty("games", out JsonElement g) && g.TryGetInt32(out int gi) ? gi : 0;
                double wrFrac = augProp.Value.TryGetProperty("win_rate", out JsonElement w) && w.TryGetDouble(out double wd) ? wd : 0.0;
                bool lowSample = augProp.Value.TryGetProperty("low_sample", out JsonElement ls) && ls.ValueKind == JsonValueKind.True;

                double wrPct = Math.Round(wrFrac * 100.0, 2);
                double prPct = Math.Round(games * 100.0 / heroTotalGames, 2);
                augMap[augProp.Name] = new[] { wrPct, prPct, games, lowSample ? 1.0 : 0.0 };
            }
            result[heroProp.Name] = augMap;
        }
        return result;
    }

    public AramkitHeroGuide ParseHeroPage(string championId, string html)
    {
        var guide = new AramkitHeroGuide
        {
            ChampionId = (championId ?? string.Empty).Trim().ToLowerInvariant()
        };

        if (string.IsNullOrEmpty(html)) return guide;

        ParseTitle(guide, html);
        ParseHeaderStats(guide, html);
        ParseDigest(guide, html);
        ParseBuild(guide, html);
        ParseBalance(guide, html);
        ParseAugments(guide, html);
        ParseTelemetry(guide, html);
        ParseTrapAugments(guide, html);

        return guide;
    }

    private static void ParseTitle(AramkitHeroGuide guide, string html)
    {
        Match m = Regex.Match(html,
            @"<h1[^>]*class=""[^""]*\btitle\b[^""]*""[^>]*>(?<v>.*?)</h1>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (!m.Success) return;

        string raw = CleanText(m.Groups["v"].Value);
        guide.Title = raw;

        Match nameMatch = Regex.Match(raw, @"^(?<name>[^（(]+)[（(](?<title>[^）)]+)[）)]");
        if (nameMatch.Success)
        {
            guide.ChampionName = nameMatch.Groups["name"].Value.Trim();
            guide.ChampionTitle = nameMatch.Groups["title"].Value.Trim();
        }
        else
        {
            guide.ChampionName = raw;
        }
    }

    private static void ParseHeaderStats(AramkitHeroGuide guide, string html)
    {
        string? head = ExtractElementByClass(html, "div", "splashhead");
        if (head is null) return;

        // Use balanced span extraction so nested <span> inside <b> (e.g. Tier badge) isn't truncated.
        foreach (string inner in ExtractAllElementsByClass(head, "span", "stat"))
        {
            Match labelMatch = Regex.Match(inner, @"^(?<label>[^<]+)");
            if (!labelMatch.Success) continue;
            string label = CleanText(labelMatch.Groups["label"].Value).TrimEnd(':', '：').Trim();

            Match bMatch = Regex.Match(inner, @"<b[^>]*>(?<v>.*?)</b>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            string value = bMatch.Success ? CleanText(bMatch.Groups["v"].Value) : string.Empty;

            switch (label)
            {
                case "排行":
                    Match rankDigits = Regex.Match(value, @"\d+");
                    if (rankDigits.Success && int.TryParse(rankDigits.Value, out int r))
                        guide.Header.Rank = r;
                    break;
                case "层级":
                    guide.Header.Tier = value;
                    break;
                case "胜率":
                    guide.Header.WinRate = value;
                    break;
                case "选取率":
                    guide.Header.PickRate = value;
                    break;
                case "定位":
                    guide.Header.Role = value;
                    break;
                default:
                    if (!string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(value))
                        guide.Header.BalanceModifiers[label] = value;
                    break;
            }
        }
    }

    private static void ParseDigest(AramkitHeroGuide guide, string html)
    {
        string? digest = ExtractElementByClass(html, "div", "digest");
        if (digest is not null) guide.Digest = CleanText(digest);
    }

    private static void ParseBuild(AramkitHeroGuide guide, string html)
    {
        Match skill = Regex.Match(html, @"技能加点[：:]\s*<b[^>]*>(?<v>.*?)</b>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (skill.Success)
            guide.Build.SkillOrder = CleanText(skill.Groups["v"].Value);

        string? panel = ExtractSectionByHeading(html, "常规出装");
        if (panel is null) return;

        string? flow = ExtractElementByClass(panel, "div", "buildflow");
        if (flow is not null)
            guide.Build.CoreItems = ParseItemChips(flow);

        Match altMatch = Regex.Match(panel,
            @"<div[^>]*class=""[^""]*\bgrouplbl\b[^""]*""[^>]*>\s*备选装备\s*</div>\s*<div[^>]*class=""[^""]*\bchips\b[^""]*""[^>]*>(?<v>.*?)</div>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (altMatch.Success)
            guide.Build.AlternativeItems = ParseItemChips(altMatch.Groups["v"].Value);
    }

    private static List<AramkitItem> ParseItemChips(string fragment)
    {
        var items = new List<AramkitItem>();
        foreach (Match m in Regex.Matches(fragment,
            @"<a[^>]*class=""[^""]*\bchip\b[^""]*""[^>]*href=""(?<href>[^""]*)""[^>]*>(?<inner>.*?)</a>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string href = m.Groups["href"].Value;
            string inner = m.Groups["inner"].Value;

            Match idMatch = Regex.Match(href, @"/items/(?<id>\d+)");
            Match imgMatch = Regex.Match(inner, @"<img[^>]*src=""(?<src>[^""]+)""", RegexOptions.IgnoreCase);
            Match titleMatch = Regex.Match(m.Value, @"title=""(?<t>[^""]*)""", RegexOptions.IgnoreCase);

            string name = titleMatch.Success
                ? WebUtility.HtmlDecode(titleMatch.Groups["t"].Value)
                : CleanText(inner);

            string? rawImg = imgMatch.Success ? imgMatch.Groups["src"].Value : null;
            items.Add(new AramkitItem
            {
                Id = idMatch.Success ? idMatch.Groups["id"].Value : string.Empty,
                Name = name,
                ImageUrl = ResolveAbsoluteUrl(rawImg)
            });
        }
        return items;
    }

    private static void ParseBalance(AramkitHeroGuide guide, string html)
    {
        string? panel = ExtractSectionByHeading(html, "平衡调整");
        if (panel is null) return;

        foreach (Match m in Regex.Matches(panel,
            @"<div[^>]*class=""[^""]*\bfaq\b[^""]*""[^>]*>(?<v>.*?)</div>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string block = m.Groups["v"].Value;
            Match h3 = Regex.Match(block, @"<h3[^>]*>(?<v>.*?)</h3>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            Match p = Regex.Match(block, @"<p[^>]*>(?<v>.*?)</p>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (!h3.Success && !p.Success) continue;

            guide.Balance.Add(new AramkitBalanceEntry
            {
                Ability = h3.Success ? CleanText(h3.Groups["v"].Value) : string.Empty,
                Description = p.Success ? CleanText(p.Groups["v"].Value) : string.Empty
            });
        }
    }

    private static void ParseAugments(AramkitHeroGuide guide, string html)
    {
        string? panel = ExtractSectionByHeading(html, "强化符文推荐");
        if (panel is null) return;

        foreach (var (label, body) in SplitByGroupLabels(panel))
        {
            if (string.IsNullOrEmpty(label)) continue;
            var group = new AramkitAugmentGroup { Tier = label };
            group.Augments.AddRange(ParseAugmentChips(body));
            if (group.Augments.Count > 0)
                guide.Augments.Add(group);
        }
    }

    private static List<AramkitAugment> ParseAugmentChips(string fragment)
    {
        var list = new List<AramkitAugment>();
        foreach (Match m in Regex.Matches(fragment,
            @"<a[^>]*class=""[^""]*\bchip\b[^""]*""[^>]*href=""(?<href>[^""]*)""[^>]*>(?<inner>.*?)</a>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string href = m.Groups["href"].Value;
            string inner = m.Groups["inner"].Value;

            Match idMatch = Regex.Match(href, @"/augments/(?<id>[^""/?#]+)");
            Match imgMatch = Regex.Match(inner, @"<img[^>]*src=""(?<src>[^""]+)""", RegexOptions.IgnoreCase);
            Match titleMatch = Regex.Match(m.Value, @"title=""(?<t>[^""]*)""", RegexOptions.IgnoreCase);
            Match rankMatch = Regex.Match(inner, @"<span[^>]*class=""[^""]*\bno\b[^""]*""[^>]*>(?<v>.*?)</span>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            Match starMatch = Regex.Match(inner, @"<span[^>]*class=""[^""]*\bstar\b[^""]*""", RegexOptions.IgnoreCase);
            Match noteMatch = Regex.Match(inner, @"<small[^>]*>(?<v>.*?)</small>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);

            string name;
            if (titleMatch.Success)
            {
                name = WebUtility.HtmlDecode(titleMatch.Groups["t"].Value);
            }
            else
            {
                MatchCollection spanMatches = Regex.Matches(inner, @"<span[^>]*>(?<v>.*?)</span>",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);
                name = spanMatches.Count > 0
                    ? CleanText(spanMatches[^1].Groups["v"].Value)
                    : CleanText(inner);
            }

            string? rawImg = imgMatch.Success ? imgMatch.Groups["src"].Value : null;
            list.Add(new AramkitAugment
            {
                Id = idMatch.Success ? idMatch.Groups["id"].Value : string.Empty,
                Name = name,
                ImageUrl = ResolveAbsoluteUrl(rawImg),
                Rank = rankMatch.Success ? CleanText(rankMatch.Groups["v"].Value) : null,
                IsStarred = starMatch.Success,
                Note = noteMatch.Success ? CleanText(noteMatch.Groups["v"].Value) : null
            });
        }
        return list;
    }

    private static void ParseTelemetry(AramkitHeroGuide guide, string html)
    {
        string? panel = ExtractSectionByHeading(html, "国服对局遥测");
        if (panel is null) return;

        // Telemetry subsections use <div class="grouplbl">...</div>.
        foreach (var (heading, body) in SplitByGroupLabels(panel))
        {
            if (heading.Contains("最优选择", StringComparison.Ordinal) ||
                heading.Contains("最优核心出装", StringComparison.Ordinal))
            {
                guide.Telemetry.BestCoreBuild = ParseTelemetryRows(body);
            }
            else if (heading.Contains("高胜率核心三件套", StringComparison.Ordinal))
            {
                guide.Telemetry.HighWinrateCore = ParseItemChips(body);
            }
            else if (heading.Contains("起手装参考", StringComparison.Ordinal))
            {
                guide.Telemetry.StartingItems = ParseStartingItems(body);
            }
            else if (heading.Contains("海克斯实测表现", StringComparison.Ordinal))
            {
                guide.Telemetry.AugmentPerformance = ParseAugmentPerformanceRows(body);
            }
        }
    }

    /// <summary>
    /// Parses mixed "&lt;a class='chip'&gt;" items and "·"-separated plain-text item names
    /// in source order (e.g. "短剑 · &lt;a href='/items/223006'&gt;狂战士胫甲&lt;/a&gt; · 暴风之剑").
    /// </summary>
    public static List<AramkitItem> ParseStartingItems(string fragment)
    {
        var result = new List<AramkitItem>();
        if (string.IsNullOrWhiteSpace(fragment)) return result;

        string target = ExtractElementByClass(fragment, "div", "chips") ?? fragment;
        var chipRegex = new Regex(
            @"<a[^>]*class=""[^""]*\bchip\b[^""]*""[^>]*href=""(?<href>[^""]*)""[^>]*>(?<inner>.*?)</a>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        static void EmitPlain(string raw, List<AramkitItem> sink)
        {
            string clean = CleanText(raw);
            if (string.IsNullOrEmpty(clean)) return;
            foreach (string part in clean.Split('·', StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                if (name.Length > 0)
                    sink.Add(new AramkitItem { Id = string.Empty, Name = name, ImageUrl = null });
            }
        }

        int pos = 0;
        foreach (Match m in chipRegex.Matches(target))
        {
            if (m.Index > pos) EmitPlain(target.Substring(pos, m.Index - pos), result);

            string href = m.Groups["href"].Value;
            string inner = m.Groups["inner"].Value;
            Match idMatch = Regex.Match(href, @"/items/(?<id>\d+)");
            Match imgMatch = Regex.Match(inner, @"<img[^>]*src=""(?<src>[^""]+)""", RegexOptions.IgnoreCase);
            Match titleMatch = Regex.Match(m.Value, @"title=""(?<t>[^""]*)""", RegexOptions.IgnoreCase);

            string name = titleMatch.Success
                ? WebUtility.HtmlDecode(titleMatch.Groups["t"].Value)
                : CleanText(inner);

            if (!string.IsNullOrEmpty(name))
            {
                result.Add(new AramkitItem
                {
                    Id = idMatch.Success ? idMatch.Groups["id"].Value : string.Empty,
                    Name = name,
                    ImageUrl = ResolveAbsoluteUrl(imgMatch.Success ? imgMatch.Groups["src"].Value : null)
                });
            }

            pos = m.Index + m.Length;
        }

        if (pos < target.Length) EmitPlain(target.Substring(pos), result);
        return result;
    }

    private static List<AramkitTelemetryRow> ParseTelemetryRows(string fragment)
    {
        var rows = new List<AramkitTelemetryRow>();
        foreach (Match tr in Regex.Matches(fragment, @"<tr[^>]*>(?<v>.*?)</tr>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var cells = new List<string>();
            foreach (Match td in Regex.Matches(tr.Groups["v"].Value, @"<td[^>]*>(?<v>.*?)</td>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                cells.Add(CleanText(td.Groups["v"].Value));
            }
            if (cells.Count > 0) rows.Add(new AramkitTelemetryRow { Cells = cells });
        }
        return rows;
    }

    private static List<AramkitAugmentPerformance> ParseAugmentPerformanceRows(string fragment)
    {
        var list = new List<AramkitAugmentPerformance>();
        foreach (Match tr in Regex.Matches(fragment, @"<tr[^>]*>(?<v>.*?)</tr>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            MatchCollection cells = Regex.Matches(tr.Groups["v"].Value, @"<td[^>]*>(?<v>.*?)</td>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (cells.Count < 5) continue;

            string nameCell = cells[1].Groups["v"].Value;
            Match idMatch = Regex.Match(nameCell, @"/augments/(?<id>[^""/?#]+)", RegexOptions.IgnoreCase);

            list.Add(new AramkitAugmentPerformance
            {
                Rank = CleanText(cells[0].Groups["v"].Value),
                AugmentName = CleanText(nameCell),
                AugmentId = idMatch.Success ? idMatch.Groups["id"].Value : string.Empty,
                Tier = CleanText(cells[2].Groups["v"].Value),
                WinRate = CleanText(cells[3].Groups["v"].Value),
                PickRate = CleanText(cells[4].Groups["v"].Value)
            });
        }
        return list;
    }

    private static void ParseTrapAugments(AramkitHeroGuide guide, string html)
    {
        foreach (Match m in Regex.Matches(html,
            @"<script[^>]*type=""application/ld\+json""[^>]*>(?<v>.*?)</script>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string json = m.Groups["v"].Value.Trim();
            if (json.Length == 0) continue;

            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (!doc.RootElement.TryGetProperty("mainEntity", out JsonElement entities) ||
                    entities.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (JsonElement q in entities.EnumerateArray())
                {
                    if (q.ValueKind != JsonValueKind.Object) continue;
                    if (!q.TryGetProperty("name", out JsonElement nameEl) || nameEl.ValueKind != JsonValueKind.String)
                        continue;
                    string name = nameEl.GetString() ?? string.Empty;
                    if (!name.Contains("陷阱", StringComparison.Ordinal)) continue;

                    if (q.TryGetProperty("acceptedAnswer", out JsonElement ans) &&
                        ans.ValueKind == JsonValueKind.Object &&
                        ans.TryGetProperty("text", out JsonElement textEl) &&
                        textEl.ValueKind == JsonValueKind.String)
                    {
                        string text = textEl.GetString() ?? string.Empty;
                        foreach (string part in text.Split(new[] { '；', ';', '，', ',' },
                                     StringSplitOptions.RemoveEmptyEntries))
                        {
                            string trimmed = part.Trim();
                            if (trimmed.Length > 0) guide.TrapAugments.Add(trimmed);
                        }
                    }
                }
            }
            catch (JsonException) { }
        }
    }

    public IReadOnlyList<AramkitTierListEntry> ParseHomeTierList(string html)
    {
        var result = new List<AramkitTierListEntry>();
        if (string.IsNullOrEmpty(html)) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in Regex.Matches(html,
            @"<a[^>]*href=""/heroes/(?<slug>[^""/?#]+)""[^>]*>(?<inner>.*?)</a>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            string slug = m.Groups["slug"].Value.Trim();
            if (slug.Length == 0 || !seen.Add(slug)) continue;

            string inner = m.Groups["inner"].Value;
            var entry = new AramkitTierListEntry { Slug = slug.ToLowerInvariant() };

            Match titleMatch = Regex.Match(m.Value, @"title=""(?<t>[^""]*)""", RegexOptions.IgnoreCase);
            if (titleMatch.Success)
            {
                entry.Name = WebUtility.HtmlDecode(titleMatch.Groups["t"].Value);
            }
            else
            {
                Match nameMatch = Regex.Match(inner,
                    @"<(?:h\d|strong|b|span)[^>]*>(?<v>.*?)</(?:h\d|strong|b|span)>",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);
                entry.Name = nameMatch.Success ? CleanText(nameMatch.Groups["v"].Value) : CleanText(inner);
            }

            Match tierMatch = Regex.Match(inner,
                @"<span[^>]*class=""[^""]*\bbadge\b[^""]*""[^>]*>(?<v>.*?)</span>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (tierMatch.Success)
            {
                string t = CleanText(tierMatch.Groups["v"].Value);
                if (t.Length > 0) entry.Tier = t;
            }

            Match wrMatch = Regex.Match(inner, @"(?<v>\d{1,3}(?:\.\d+)?%)");
            if (wrMatch.Success) entry.WinRate = wrMatch.Groups["v"].Value;

            Match rankMatch = Regex.Match(inner, @"#\s*(?<v>\d+)");
            if (rankMatch.Success && int.TryParse(rankMatch.Groups["v"].Value, out int r))
                entry.Rank = r;

            result.Add(entry);
        }

        return result;
    }

    private static string? ResolveAbsoluteUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return url;
        return url.StartsWith('/') ? $"{BaseUrl}{url}" : $"{BaseUrl}/{url}";
    }

    private static string DecodeUtf8(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.UTF8.GetString(bytes);
    }

    private static string? ExtractElementByClass(string html, string tagName, string className)
    {
        List<string> all = ExtractAllElementsByClass(html, tagName, className, maxCount: 1);
        return all.Count > 0 ? all[0] : null;
    }

    private static List<string> ExtractAllElementsByClass(
        string html,
        string tagName,
        string className,
        int maxCount = int.MaxValue)
    {
        var results = new List<string>();
        var openRegex = new Regex(
            $@"<{tagName}\b[^>]*class=""[^""]*\b{Regex.Escape(className)}\b[^""]*""[^>]*>",
            RegexOptions.IgnoreCase);
        var tagRegex = new Regex($@"<(/?){tagName}\b[^>]*>", RegexOptions.IgnoreCase);

        int searchAt = 0;
        while (searchAt < html.Length && results.Count < maxCount)
        {
            Match m = openRegex.Match(html, searchAt);
            if (!m.Success) break;

            int start = m.Index + m.Length;
            int depth = 1;
            int i = start;
            int end = html.Length;

            while (i < html.Length)
            {
                Match next = tagRegex.Match(html, i);
                if (!next.Success) break;

                if (next.Groups[1].Value == "/")
                {
                    depth--;
                    if (depth == 0)
                    {
                        end = next.Index;
                        i = next.Index + next.Length;
                        break;
                    }
                }
                else
                {
                    depth++;
                }
                i = next.Index + next.Length;
            }

            results.Add(html.Substring(start, end - start));
            searchAt = Math.Max(i, start + 1);
        }

        return results;
    }

    private static string? ExtractSectionByHeading(string html, string headingFragment)
    {
        var h2Regex = new Regex(@"<h2\b[^>]*>(?<v>.*?)</h2>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        Match? target = null;
        foreach (Match m in h2Regex.Matches(html))
        {
            if (CleanText(m.Groups["v"].Value).Contains(headingFragment, StringComparison.Ordinal))
            {
                target = m;
                break;
            }
        }
        if (target is null) return null;

        int start = target.Index + target.Length;
        Match next = h2Regex.Match(html, start);
        int end = next.Success ? next.Index : html.Length;
        return html.Substring(start, end - start);
    }

    private static List<(string Label, string Body)> SplitByGroupLabels(string panel)
    {
        var result = new List<(string, string)>();
        var labelRegex = new Regex(
            @"<div[^>]*class=""[^""]*\bgrouplbl\b[^""]*""[^>]*>(?<v>.*?)</div>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        MatchCollection matches = labelRegex.Matches(panel);

        for (int i = 0; i < matches.Count; i++)
        {
            string label = CleanText(matches[i].Groups["v"].Value);
            int start = matches[i].Index + matches[i].Length;
            int end = (i + 1 < matches.Count) ? matches[i + 1].Index : panel.Length;
            if (end > start)
                result.Add((label, panel.Substring(start, end - start)));
        }
        return result;
    }

    private static string CleanText(string? html)
    {
        if (string.IsNullOrEmpty(html)) return string.Empty;
        string noTags = TagRegex.Replace(html, " ");
        string decoded = WebUtility.HtmlDecode(noTags);
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }
}
