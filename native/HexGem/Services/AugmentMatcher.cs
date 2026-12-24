using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HexGem.Models;

namespace HexGem.Services;

public sealed record AugmentChoiceEvaluation(
    int SlotIndex,
    string OcrRawText,
    string? MatchedName,
    string? WinRateText,
    bool IsHeroSpecificWinRate,
    string? PickRateText,
    string? RankBadge,
    string? RarityLabel,
    bool IsSpecialRecommended,
    bool IsTrap,
    string? Note,
    double? CardCenterXRatio = null,
    double? CardTopRatio = null,
    string? HeroName = null,
    int? SampleGames = null,
    bool IsLowSample = false,
    string? DataSourceLabel = null,
    MatchedAugmentCombo? ActiveCombo = null,
    string? AugmentSummary = null);

/// <summary>
/// Pure matcher mapping OCR text from each of the 3 in-game augment card title strips
/// to hero-specific per-augment telemetry (full 173-hero dataset / ARAMKit top-10)
/// with global winrate fallback only when hero-specific sample data does not exist.
/// Never substitutes unoffered augments.
/// </summary>
public sealed class AugmentMatcher
{
    private const double SimilarityThreshold = 0.56;

    private sealed class CandidateCacheSnapshot
    {
        public AramkitHeroGuide? HeroGuide;
        public IReadOnlyDictionary<string, HeroAugmentStatEntry>? HeroStats;
        public int HeroStatsCount;
        public IReadOnlyDictionary<string, AugmentCatalogEntry>? KnownMap;
        public int KnownMapCount;
        public (string Name, string Norm)[] SortedCandidates = Array.Empty<(string, string)>();
        public string? BangCandidate;
    }

    private readonly object _cacheLock = new();
    private CandidateCacheSnapshot? _candidateCache;

    private (string Name, string Norm)[] GetOrBuildSortedCandidates(
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        out string? bangCandidate)
    {
        int heroCount = heroAugmentStats?.Count ?? 0;
        int knownCount = knownAugmentsByName.Count;

        CandidateCacheSnapshot? snap = _candidateCache;
        if (snap is not null &&
            ReferenceEquals(snap.HeroGuide, heroGuide) &&
            ReferenceEquals(snap.HeroStats, heroAugmentStats) &&
            snap.HeroStatsCount == heroCount &&
            ReferenceEquals(snap.KnownMap, knownAugmentsByName) &&
            snap.KnownMapCount == knownCount)
        {
            bangCandidate = snap.BangCandidate;
            return snap.SortedCandidates;
        }

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        if (heroGuide is not null)
        {
            foreach (AramkitAugmentGroup group in heroGuide.Augments)
            {
                foreach (AramkitAugment aug in group.Augments)
                {
                    if (!string.IsNullOrWhiteSpace(aug.Name))
                        candidates.Add(aug.Name);
                }
            }

            foreach (string trap in heroGuide.TrapAugments)
            {
                if (!string.IsNullOrWhiteSpace(trap))
                    candidates.Add(trap);
            }

            foreach (AramkitAugmentPerformance perf in heroGuide.Telemetry.AugmentPerformance)
            {
                if (!string.IsNullOrWhiteSpace(perf.AugmentName))
                    candidates.Add(perf.AugmentName);
            }
        }

        if (heroAugmentStats is not null)
        {
            foreach (HeroAugmentStatEntry entry in heroAugmentStats.Values)
            {
                if (!string.IsNullOrWhiteSpace(entry.AugmentName))
                    candidates.Add(entry.AugmentName);
            }
        }

        foreach (string name in knownAugmentsByName.Keys)
        {
            if (!string.IsNullOrWhiteSpace(name))
                candidates.Add(name);
        }

        string? foundBang = null;
        var list = new List<(string Name, string Norm)>(candidates.Count);
        foreach (string c in candidates)
        {
            string norm = Normalize(c);
            if (norm.Length == 0) continue;
            if (foundBang is null && string.Equals(norm, "邦", StringComparison.Ordinal))
                foundBang = c;
            if (norm.Length >= 2)
                list.Add((c, norm));
        }

        // Longest candidate first so "升级：无尽之刃" beats "无尽之刃"
        list.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length));
        (string Name, string Norm)[] arr = list.ToArray();

        var next = new CandidateCacheSnapshot
        {
            HeroGuide = heroGuide,
            HeroStats = heroAugmentStats,
            HeroStatsCount = heroCount,
            KnownMap = knownAugmentsByName,
            KnownMapCount = knownCount,
            SortedCandidates = arr,
            BangCandidate = foundBang
        };
        lock (_cacheLock)
        {
            _candidateCache = next;
        }
        bangCandidate = foundBang;
        return arr;
    }

    public AugmentChoiceEvaluation EvaluateChoice(
        int slotIndex,
        string ocrText,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName) =>
        EvaluateChoice(slotIndex, ocrText, heroGuide, knownAugmentsByName, null, null, null, null, null);

    public AugmentChoiceEvaluation EvaluateChoice(
        int slotIndex,
        string ocrText,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        string? heroName,
        double? heroBaseWinRatePct,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        Func<string, MatchedAugmentCombo?>? comboResolver = null,
        Func<string, string?>? summaryResolver = null)
    {
        ocrText ??= string.Empty;
        string normalizedOcr = Normalize(ocrText);
        if (normalizedOcr.Length == 0)
        {
            return EmptySlot(slotIndex, ocrText, heroName);
        }

        (string Name, string Norm)[] sortedCandidates = GetOrBuildSortedCandidates(
            heroGuide, heroAugmentStats, knownAugmentsByName, out string? bangCandidate);

        if (sortedCandidates.Length == 0 && bangCandidate is null)
        {
            return EmptySlot(slotIndex, ocrText, heroName);
        }

        // 1. Exact normalized containment (longest candidate wins so "升级：无尽之刃" beats "无尽之刃")
        string? matchedName = null;
        if (normalizedOcr.Length >= 2)
        {
            for (int i = 0; i < sortedCandidates.Length; i++)
            {
                if (normalizedOcr.Contains(sortedCandidates[i].Norm, StringComparison.Ordinal))
                {
                    matchedName = sortedCandidates[i].Name;
                    break;
                }
            }
        }

        // Single-character augment ("邦！") strict match when normalized line/text equals "邦" or raw text has "邦！"
        if (matchedName is null && bangCandidate is not null)
        {
            bool exactBang = string.Equals(normalizedOcr, "邦", StringComparison.Ordinal)
                || ocrText.Contains("邦！", StringComparison.Ordinal)
                || ocrText.Contains("邦!", StringComparison.Ordinal)
                || ocrText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                          .Any(l => string.Equals(Normalize(l), "邦", StringComparison.Ordinal));
            if (exactBang)
                matchedName = bangCandidate;
        }

        // 2. Fuzzy similarity across OCR lines, full text, and category-tag-stripped probes
        if (matchedName is null && normalizedOcr.Length >= 2)
        {
            string[] lines = BuildFuzzyProbes(ocrText, normalizedOcr);

            double bestScore = 0.0;
            string? bestCandidate = null;

            for (int i = 0; i < sortedCandidates.Length; i++)
            {
                string normCandidate = sortedCandidates[i].Norm;
                for (int j = 0; j < lines.Length; j++)
                {
                    double score = Similarity(lines[j], normCandidate);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestCandidate = sortedCandidates[i].Name;
                    }
                }
            }

            if (bestCandidate is not null && bestScore >= SimilarityThreshold)
                matchedName = bestCandidate;
        }

        if (matchedName is null)
        {
            return EmptySlot(slotIndex, ocrText, heroName);
        }

        string normMatched = Normalize(matchedName);
        string? winRateText = null;
        bool isHeroSpecificWinRate = false;
        string? pickRateText = null;
        string? rankBadge = null;
        string? rarityLabel = null;
        string? note = null;
        bool isStarred = false;
        bool isTrap = false;
        string? tier = null;
        double pickRateVal = 0.0;
        int? sampleGames = null;
        bool isLowSample = false;
        string? dataSourceLabel = null;
        string? guideAugmentId = null;

        if (heroGuide is not null)
        {
            foreach (AramkitAugmentGroup group in heroGuide.Augments)
            {
                AramkitAugment? found = group.Augments.FirstOrDefault(a =>
                    string.Equals(Normalize(a.Name), normMatched, StringComparison.Ordinal));
                if (found is null) continue;

                rarityLabel = group.Tier;
                guideAugmentId = found.Id;
                if (!string.IsNullOrWhiteSpace(found.Rank)) rankBadge = found.Rank;
                if (found.IsStarred) isStarred = true;
                if (!string.IsNullOrWhiteSpace(found.Note)) note = found.Note;
                break;
            }

            isTrap = heroGuide.TrapAugments.Any(t =>
                string.Equals(Normalize(t), normMatched, StringComparison.Ordinal));
        }

        AramkitAugmentPerformance? perfEntry = heroGuide?.Telemetry.AugmentPerformance
            .FirstOrDefault(p => string.Equals(Normalize(p.AugmentName), normMatched, StringComparison.Ordinal));

        // Priority 1: Full per-hero × per-augment telemetry dataset (unified cohort across all 173 champions)
        HeroAugmentStatEntry? heroStat = null;
        if (heroAugmentStats is not null && heroAugmentStats.Count > 0)
        {
            heroAugmentStats.TryGetValue(normMatched, out heroStat);
            if (heroStat is null)
                heroAugmentStats.TryGetValue(matchedName, out heroStat);
            if (heroStat is null && !string.IsNullOrWhiteSpace(perfEntry?.AugmentId))
                heroAugmentStats.TryGetValue(perfEntry.AugmentId, out heroStat);
            if (heroStat is null && !string.IsNullOrWhiteSpace(guideAugmentId))
                heroAugmentStats.TryGetValue(guideAugmentId, out heroStat);
        }

        if (heroStat is not null)
        {
            winRateText = $"{heroStat.WinRatePct:F1}%";
            isHeroSpecificWinRate = true;
            pickRateVal = heroStat.PickRatePct;
            pickRateText = heroStat.PickRatePct > 0 ? $"{heroStat.PickRatePct:F1}%" : perfEntry?.PickRate;
            sampleGames = heroStat.Games;
            isLowSample = heroStat.IsLowSample;
            tier = perfEntry?.Tier;
            rarityLabel ??= MapRarity(heroStat.Rarity);
            dataSourceLabel = "本英雄实测";
        }
        else if (perfEntry is not null && !string.IsNullOrWhiteSpace(perfEntry.WinRate))
        {
            // Priority 2: Hero-specific ARAMKit top-10 telemetry table
            winRateText = perfEntry.WinRate;
            isHeroSpecificWinRate = true;
            pickRateText = perfEntry.PickRate;
            tier = perfEntry.Tier;
            pickRateVal = ParsePercent(perfEntry.PickRate);
            dataSourceLabel = "ARAMKit 本英雄";
        }
        else if (TryLookupByName(knownAugmentsByName, matchedName, out AugmentCatalogEntry? globalEntry) &&
                 !string.IsNullOrWhiteSpace(globalEntry.GlobalWinRate))
        {
            // Priority 3: Global ARAMKit augment winrate & pickrate when absent from both hero datasets
            winRateText = globalEntry.GlobalWinRate;
            isHeroSpecificWinRate = false;
            pickRateText = globalEntry.GlobalPickRate;
            tier = globalEntry.GlobalTier;
            pickRateVal = ParsePercent(globalEntry.GlobalPickRate);
            dataSourceLabel = "全英雄参考";
        }

        MatchedAugmentCombo? activeCombo = null;
        if (comboResolver is not null)
        {
            try { activeCombo = comboResolver(matchedName); }
            catch { activeCombo = null; }
        }

        string? augmentSummary = null;
        if (summaryResolver is not null)
        {
            try { augmentSummary = summaryResolver(matchedName); }
            catch { augmentSummary = null; }
        }
        augmentSummary ??= activeCombo?.EffectSummary;

        // Priority rule: hero-specific ARAMKit starred/top rank, T1 with strong pick rate,
        // strong positive winrate delta above hero's baseline, or strong active combo synergy
        bool isTopRank = rankBadge is "#1" or "#2";
        bool isT1HighPick = isHeroSpecificWinRate &&
                            string.Equals(tier, "T1", StringComparison.OrdinalIgnoreCase) &&
                            pickRateVal >= 8.0;
        bool isStrongHeroStat = heroStat is { IsLowSample: false, Games: >= 800 } &&
                                heroStat.WinRatePct >= (heroBaseWinRatePct ?? 50.0) + 2.5;
        bool isStrongCombo = activeCombo is { DeltaPct: >= 5.0 } && !isTrap && !isLowSample;
        bool isSpecialRecommended = !isTrap && !isLowSample &&
                                    (isStarred || isTopRank || isT1HighPick || isStrongHeroStat || isStrongCombo);

        return new AugmentChoiceEvaluation(
            slotIndex,
            ocrText,
            matchedName,
            winRateText,
            isHeroSpecificWinRate,
            pickRateText,
            rankBadge,
            rarityLabel,
            isSpecialRecommended,
            isTrap,
            note,
            HeroName: heroName,
            SampleGames: sampleGames,
            IsLowSample: isLowSample,
            DataSourceLabel: dataSourceLabel,
            ActiveCombo: activeCombo,
            AugmentSummary: augmentSummary);
    }

    private static AugmentChoiceEvaluation EmptySlot(int slotIndex, string raw, string? heroName) =>
        new(slotIndex, raw, null, null, false, null, null, null, false, false, null, HeroName: heroName);

    private static string? MapRarity(string? rarity) => rarity?.ToLowerInvariant() switch
    {
        "prismatic" => "棱彩",
        "gold" => "金色",
        "silver" => "银色",
        _ => null
    };

    private static bool TryLookupByName(
        IReadOnlyDictionary<string, AugmentCatalogEntry> map,
        string name,
        out AugmentCatalogEntry entry)
    {
        string normTarget = Normalize(name);

        if (map.TryGetValue(name, out AugmentCatalogEntry? exact) && exact is not null)
        {
            if (!string.IsNullOrWhiteSpace(exact.GlobalWinRate) || normTarget.Length == 0)
            {
                entry = exact;
                return true;
            }
        }

        AugmentCatalogEntry? fallback = exact;
        if (normTarget.Length > 0)
        {
            foreach (var kv in map)
            {
                if (kv.Value is null) continue;
                if (!string.Equals(Normalize(kv.Key), normTarget, StringComparison.Ordinal)) continue;

                if (!string.IsNullOrWhiteSpace(kv.Value.GlobalWinRate))
                {
                    entry = kv.Value;
                    return true;
                }
                fallback ??= kv.Value;
            }
        }

        if (fallback is not null)
        {
            entry = fallback;
            return true;
        }

        entry = null!;
        return false;
    }

    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            switch (ch)
            {
                case '：': case ':': case '！': case '!': case '·': case '•': case '・':
                case '。': case '.': case '，': case ',': case '、': case '；': case ';':
                case '“': case '”': case '"': case '\'': case '‘': case '’':
                case '（': case '）': case '(': case ')': case '【': case '】':
                case '[': case ']': case '—': case '-': case '_':
                    continue;
                default:
                    sb.Append(char.ToUpperInvariant(ch));
                    break;
            }
        }
        return sb.ToString();
    }

    private static readonly string[] CategorySuffixTags =
    {
        "功能任务线", "伤害任务线", "防御任务线", "辅助任务线",
        "任务线", "功能", "伤害", "防御", "辅助"
    };

    private static string[] BuildFuzzyProbes(string ocrText, string normalizedOcr)
    {
        var list = new List<string>();
        var rawLines = ocrText
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .Where(s => s.Length >= 2);

        foreach (string line in rawLines)
        {
            list.Add(line);
            AddStrippedTagProbes(line, list);
        }

        if (normalizedOcr.Length >= 2)
        {
            list.Add(normalizedOcr);
            AddStrippedTagProbes(normalizedOcr, list);
        }

        return list.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static void AddStrippedTagProbes(string normalized, List<string> target)
    {
        foreach (string tag in CategorySuffixTags)
        {
            if (normalized.Length > tag.Length + 1 && normalized.EndsWith(tag, StringComparison.Ordinal))
            {
                string trimmed = normalized[..^tag.Length];
                if (trimmed.Length >= 2)
                    target.Add(trimmed);
            }
        }
    }

    internal static double ParsePercent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0.0;
        string cleaned = text.Trim().TrimEnd('%').Trim();
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : 0.0;
    }

    internal static double Similarity(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1.0;
        if (a.Length == 0 || b.Length == 0) return 0.0;

        // OCR line contains the full candidate name (+ extra category words / noise): high confidence
        if (a.Contains(b, StringComparison.Ordinal))
        {
            return 0.78 + 0.22 * ((double)b.Length / a.Length);
        }

        // Candidate is longer than OCR fragment (partial OCR read): weight strictly by coverage ratio
        // so ambiguous 2-char fragments like "暴击" cannot falsely win 4-char augments ("暴击飞弹" vs "关键暴击").
        if (b.Contains(a, StringComparison.Ordinal))
        {
            return (double)a.Length / b.Length;
        }

        int dist = Levenshtein(a, b);
        int maxLen = Math.Max(a.Length, b.Length);
        return 1.0 - (double)dist / maxLen;
    }

    private static int Levenshtein(string a, string b)
    {
        int lenB = b.Length;
        Span<int> prev = lenB < 64 ? stackalloc int[lenB + 1] : new int[lenB + 1];
        Span<int> curr = lenB < 64 ? stackalloc int[lenB + 1] : new int[lenB + 1];
        for (int j = 0; j <= lenB; j++) prev[j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            char ai = a[i - 1];
            for (int j = 1; j <= lenB; j++)
            {
                int cost = ai == b[j - 1] ? 0 : 1;
                int insDel = curr[j - 1] < prev[j] ? curr[j - 1] + 1 : prev[j] + 1;
                int sub = prev[j - 1] + cost;
                curr[j] = insDel < sub ? insDel : sub;
            }
            curr.CopyTo(prev);
        }
        return prev[lenB];
    }

    public (string? BestCandidate, double BestScore) FindClosestCandidate(
        string? ocrText,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName)
    {
        if (string.IsNullOrWhiteSpace(ocrText)) return (null, 0.0);

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        if (heroGuide is not null)
        {
            foreach (AramkitAugmentGroup group in heroGuide.Augments)
                foreach (AramkitAugment aug in group.Augments)
                    if (!string.IsNullOrWhiteSpace(aug.Name)) candidates.Add(aug.Name);
            foreach (string trap in heroGuide.TrapAugments)
                if (!string.IsNullOrWhiteSpace(trap)) candidates.Add(trap);
            foreach (AramkitAugmentPerformance perf in heroGuide.Telemetry.AugmentPerformance)
                if (!string.IsNullOrWhiteSpace(perf.AugmentName)) candidates.Add(perf.AugmentName);
        }
        foreach (string name in knownAugmentsByName.Keys)
            if (!string.IsNullOrWhiteSpace(name)) candidates.Add(name);

        string[] lines = ocrText
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .Where(s => s.Length >= 2)
            .Concat(new[] { Normalize(ocrText) })
            .Where(s => s.Length >= 2)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        double bestScore = 0.0;
        string? bestCandidate = null;
        foreach (string candidate in candidates)
        {
            string normCand = Normalize(candidate);
            if (normCand.Length < 2) continue;
            foreach (string probe in lines)
            {
                double s = Similarity(probe, normCand);
                if (s > bestScore)
                {
                    bestScore = s;
                    bestCandidate = candidate;
                }
            }
        }
        return (bestCandidate, bestScore);
    }
}
