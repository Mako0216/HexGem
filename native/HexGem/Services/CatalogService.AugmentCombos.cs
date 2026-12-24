using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using HexGem.Models;

namespace HexGem.Services;

public sealed partial class CatalogService
{
    private const string AugmentCombosResourceName = "HexGem.Resources.augment_combos_bundle.json";
    private const string AugmentCombosCacheFileName = "augment_combos_bundle.json";

    private sealed record ComboSnapshot(
        AugmentCombosBundle Bundle,
        Dictionary<string, string> IdByNormName,
        Dictionary<string, string> NormNameById,
        Dictionary<string, string> DisplayNameByNorm,
        Dictionary<string, string> SummaryByNorm,
        Dictionary<string, List<(string PartnerNorm, AugmentComboPair Pair)>> GlobalCombos,
        Dictionary<int, Dictionary<string, List<(string PartnerNorm, AugmentComboPair Pair)>>> HeroCombos);

    private ComboSnapshot? _comboSnapshot;
    private readonly object _comboLock = new();
    private volatile bool _combosLoaded;

    public long CurrentAugmentCombosBuildTimeMs
    {
        get
        {
            EnsureAugmentCombosLoaded();
            return Volatile.Read(ref _comboSnapshot)?.Bundle.BuildTimeUnixMs ?? 0;
        }
    }

    public AugmentCombosBundle? CurrentAugmentCombosBundle
    {
        get
        {
            EnsureAugmentCombosLoaded();
            return Volatile.Read(ref _comboSnapshot)?.Bundle;
        }
    }

    private void EnsureAugmentCombosLoaded()
    {
        if (_combosLoaded) return;
        lock (_comboLock)
        {
            if (_combosLoaded) return;
            AugmentCombosBundle? embedded = TryLoadEmbeddedAugmentCombos();
            AugmentCombosBundle? cached = TryLoadCachedAugmentCombos();

            AugmentCombosBundle? chosen =
                cached is not null && (embedded is null || cached.BuildTimeUnixMs > embedded.BuildTimeUnixMs)
                    ? cached
                    : embedded;

            if (chosen is not null)
                PublishAugmentCombosBundle(chosen);
            _combosLoaded = true;
        }
    }

    private static AugmentCombosBundle? TryLoadEmbeddedAugmentCombos()
    {
        try
        {
            return DeserializeEmbeddedResource<AugmentCombosBundle>(AugmentCombosResourceName);
        }
        catch { return null; }
    }

    private AugmentCombosBundle? TryLoadCachedAugmentCombos()
    {
        try
        {
            string path = Path.Combine(CacheDir, AugmentCombosCacheFileName);
            if (!File.Exists(path)) return null;
            using FileStream fs = File.OpenRead(path);
            return JsonSerializer.Deserialize<AugmentCombosBundle>(fs, JsonOpts);
        }
        catch { return null; }
    }

    public void SaveAugmentCombosBundleCache(AugmentCombosBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        try
        {
            Directory.CreateDirectory(CacheDir);
            string path = Path.Combine(CacheDir, AugmentCombosCacheFileName);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(bundle, CompactJsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }

        PublishAugmentCombosBundle(bundle);
    }

    public void PublishAugmentCombosBundle(AugmentCombosBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        var idByNorm = new Dictionary<string, string>(StringComparer.Ordinal);
        var normById = new Dictionary<string, string>(StringComparer.Ordinal);
        var displayByNorm = new Dictionary<string, string>(StringComparer.Ordinal);
        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (id, meta) in bundle.Augments)
        {
            if (string.IsNullOrWhiteSpace(id) || meta is null || string.IsNullOrWhiteSpace(meta.Name))
                continue;

            string trimmed = meta.Name.Trim();
            string norm = AugmentMatcher.Normalize(trimmed);
            if (norm.Length == 0) continue;

            idByNorm[norm] = id;
            normById[id] = norm;
            displayByNorm[norm] = trimmed;
            if (!string.IsNullOrWhiteSpace(meta.Summary))
                summaries[norm] = meta.Summary.Trim();
        }

        // Fallback mapping from CatalogService.Augments for any IDs absent in combo bundle metadata
        foreach (var (id, augEntry) in Augments)
        {
            if (string.IsNullOrWhiteSpace(augEntry.Name)) continue;
            string norm = AugmentMatcher.Normalize(augEntry.Name);
            if (norm.Length == 0) continue;
            idByNorm.TryAdd(norm, id);
            normById.TryAdd(id, norm);
            displayByNorm.TryAdd(norm, augEntry.Name.Trim());
        }

        var globalIndex = new Dictionary<string, List<(string PartnerNorm, AugmentComboPair Pair)>>(StringComparer.Ordinal);
        foreach (AugmentComboPair pair in bundle.GlobalCombos)
        {
            if (!normById.TryGetValue(pair.A, out string? normA) ||
                !normById.TryGetValue(pair.B, out string? normB) ||
                normA == normB)
                continue;

            AddComboEdge(globalIndex, normA, normB, pair);
            AddComboEdge(globalIndex, normB, normA, pair);
        }

        var heroIndex = new Dictionary<int, Dictionary<string, List<(string PartnerNorm, AugmentComboPair Pair)>>>();
        foreach (var (heroKeyStr, pairs) in bundle.HeroCombos)
        {
            if (!int.TryParse(heroKeyStr, out int champKey) || pairs is null)
                continue;

            var perHero = new Dictionary<string, List<(string PartnerNorm, AugmentComboPair Pair)>>(StringComparer.Ordinal);
            foreach (AugmentComboPair pair in pairs)
            {
                if (!normById.TryGetValue(pair.A, out string? normA) ||
                    !normById.TryGetValue(pair.B, out string? normB) ||
                    normA == normB)
                    continue;

                AddComboEdge(perHero, normA, normB, pair);
                AddComboEdge(perHero, normB, normA, pair);
            }

            if (perHero.Count > 0)
                heroIndex[champKey] = perHero;
        }

        var nextSnap = new ComboSnapshot(bundle, idByNorm, normById, displayByNorm, summaries, globalIndex, heroIndex);
        lock (_comboLock)
        {
            Volatile.Write(ref _comboSnapshot, nextSnap);
        }
    }

    private static void AddComboEdge(
        Dictionary<string, List<(string PartnerNorm, AugmentComboPair Pair)>> index,
        string keyNorm,
        string partnerNorm,
        AugmentComboPair pair)
    {
        if (!index.TryGetValue(keyNorm, out var list))
        {
            list = new List<(string PartnerNorm, AugmentComboPair Pair)>();
            index[keyNorm] = list;
        }
        list.Add((partnerNorm, pair));
    }

    public string? GetAugmentSummary(string? augmentName)
    {
        EnsureAugmentCombosLoaded();
        ComboSnapshot? snap = Volatile.Read(ref _comboSnapshot);
        if (snap is null || string.IsNullOrWhiteSpace(augmentName)) return null;
        string norm = AugmentMatcher.Normalize(augmentName);
        return norm.Length > 0 && snap.SummaryByNorm.TryGetValue(norm, out string? s) ? s : null;
    }

    /// <summary>
    /// Resolves the strongest ARAMKit augment combination pairing <paramref name="candidateName"/>
    /// with any already-selected augment in <paramref name="ownedAugmentNames"/>.
    /// Prioritizes hero-specific pairs for <paramref name="championKey"/> before global pairs.
    /// </summary>
    public MatchedAugmentCombo? FindBestComboWithOwned(
        int championKey,
        string? candidateName,
        IReadOnlyCollection<string>? ownedAugmentNames)
    {
        EnsureAugmentCombosLoaded();
        ComboSnapshot? snap = Volatile.Read(ref _comboSnapshot);
        if (snap is null || string.IsNullOrWhiteSpace(candidateName) || ownedAugmentNames is null || ownedAugmentNames.Count == 0)
            return null;

        string candidateNorm = AugmentMatcher.Normalize(candidateName);
        if (candidateNorm.Length == 0) return null;

        var ownedNorm = new HashSet<string>(StringComparer.Ordinal);
        foreach (string owned in ownedAugmentNames)
        {
            string norm = AugmentMatcher.Normalize(owned);
            if (norm.Length > 0 && !string.Equals(norm, candidateNorm, StringComparison.Ordinal))
                ownedNorm.Add(norm);
        }
        if (ownedNorm.Count == 0) return null;

        if (championKey > 0 &&
            snap.HeroCombos.TryGetValue(championKey, out var heroPairs) &&
            heroPairs.TryGetValue(candidateNorm, out var heroEdges))
        {
            MatchedAugmentCombo? heroBest = SelectBestComboEdge(snap, candidateNorm, heroEdges, ownedNorm, isHeroSpecific: true);
            if (heroBest is not null)
                return heroBest;
        }

        if (snap.GlobalCombos.TryGetValue(candidateNorm, out var globalEdges))
            return SelectBestComboEdge(snap, candidateNorm, globalEdges, ownedNorm, isHeroSpecific: false);

        return null;
    }

    private static MatchedAugmentCombo? SelectBestComboEdge(
        ComboSnapshot snap,
        string candidateNorm,
        List<(string PartnerNorm, AugmentComboPair Pair)> edges,
        HashSet<string> ownedNorm,
        bool isHeroSpecific)
    {
        MatchedAugmentCombo? best = null;
        double bestDelta = double.NegativeInfinity;
        double bestWr = double.NegativeInfinity;

        foreach (var (partnerNorm, pair) in edges)
        {
            if (!ownedNorm.Contains(partnerNorm)) continue;
            if (!(pair.Delta > 0 || pair.Wr >= 52.0)) continue;

            if (pair.Delta > bestDelta || (Math.Abs(pair.Delta - bestDelta) < 1e-9 && pair.Wr > bestWr))
            {
                bestDelta = pair.Delta;
                bestWr = pair.Wr;

                string partnerName = snap.DisplayNameByNorm.TryGetValue(partnerNorm, out string? dn) ? dn : partnerNorm;
                string partnerId = snap.IdByNormName.TryGetValue(partnerNorm, out string? pid) ? pid : string.Empty;

                // Show concise effect summary of candidate/partner synergy if available
                string? summary = snap.SummaryByNorm.TryGetValue(candidateNorm, out string? cs) && !string.IsNullOrWhiteSpace(cs)
                    ? cs
                    : (snap.SummaryByNorm.TryGetValue(partnerNorm, out string? ps) ? ps : null);

                best = new MatchedAugmentCombo(
                    PartnerId: partnerId,
                    PartnerName: partnerName,
                    ComboWinRatePct: pair.Wr,
                    DeltaPct: pair.Delta,
                    IsHeroSpecific: isHeroSpecific,
                    EffectSummary: summary,
                    SampleGames: pair.N);
            }
        }

        return best;
    }
}
