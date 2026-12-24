using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HexGem.Models;

namespace HexGem.Services;

public sealed partial class CatalogService
{
    private static readonly object _customBuildsLock = new();
    private const string CustomBuildsFileName = "custom_builds.json";
    private const string LeaderboardsCacheFileName = "leaderboards_snapshot.json";

    private string CustomBuildsPath => Path.Combine(AppDataDir, CustomBuildsFileName);

    private Dictionary<string, HeroBuildCustomization> LoadCustomBuildsInternal()
    {
        try
        {
            if (!File.Exists(CustomBuildsPath))
                return new Dictionary<string, HeroBuildCustomization>(StringComparer.OrdinalIgnoreCase);

            string json = File.ReadAllText(CustomBuildsPath);
            if (string.IsNullOrWhiteSpace(json))
                return new Dictionary<string, HeroBuildCustomization>(StringComparer.OrdinalIgnoreCase);

            var dict = JsonSerializer.Deserialize<Dictionary<string, HeroBuildCustomization>>(json, JsonOpts);
            return dict is null
                ? new Dictionary<string, HeroBuildCustomization>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, HeroBuildCustomization>(dict, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, HeroBuildCustomization>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveCustomBuildsInternal(Dictionary<string, HeroBuildCustomization> builds)
    {
        Directory.CreateDirectory(AppDataDir);
        string json = JsonSerializer.Serialize(builds, JsonOpts);
        string tmp = CustomBuildsPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, CustomBuildsPath, overwrite: true);
    }

    public HeroBuildCustomization? GetBuildCustomization(string? championId)
    {
        if (string.IsNullOrWhiteSpace(championId)) return null;
        string key = championId.Trim();

        lock (_customBuildsLock)
        {
            var builds = LoadCustomBuildsInternal();
            if (!builds.TryGetValue(key, out HeroBuildCustomization? source) || source is null)
                return null;

            return new HeroBuildCustomization
            {
                ChampionId = source.ChampionId,
                SelectedStrategyId = source.SelectedStrategyId,
                CustomStarterItemIds = source.CustomStarterItemIds is null ? null : new List<string>(source.CustomStarterItemIds),
                CustomCoreItemIds = source.CustomCoreItemIds is null ? null : new List<string>(source.CustomCoreItemIds),
                CustomAlternativeItemIds = source.CustomAlternativeItemIds is null ? null : new List<string>(source.CustomAlternativeItemIds)
            };
        }
    }

    public void SaveBuildCustomization(HeroBuildCustomization customization)
    {
        if (customization is null || string.IsNullOrWhiteSpace(customization.ChampionId)) return;
        string key = customization.ChampionId.Trim();

        lock (_customBuildsLock)
        {
            var builds = LoadCustomBuildsInternal();
            builds[key] = new HeroBuildCustomization
            {
                ChampionId = key,
                SelectedStrategyId = customization.SelectedStrategyId,
                CustomStarterItemIds = customization.CustomStarterItemIds is null ? null : new List<string>(customization.CustomStarterItemIds),
                CustomCoreItemIds = customization.CustomCoreItemIds is null ? null : new List<string>(customization.CustomCoreItemIds),
                CustomAlternativeItemIds = customization.CustomAlternativeItemIds is null ? null : new List<string>(customization.CustomAlternativeItemIds)
            };
            SaveCustomBuildsInternal(builds);
        }
    }

    public void ClearBuildCustomization(string? championId)
    {
        if (string.IsNullOrWhiteSpace(championId)) return;
        string key = championId.Trim();

        lock (_customBuildsLock)
        {
            var builds = LoadCustomBuildsInternal();
            if (builds.Remove(key))
                SaveCustomBuildsInternal(builds);
        }
    }

    public void SaveLeaderboardsCache(AramkitLeaderboardsSnapshot snapshot)
    {
        if (snapshot is null) return;
        try
        {
            Directory.CreateDirectory(CacheDir);
            string path = Path.Combine(CacheDir, LeaderboardsCacheFileName);
            string json = JsonSerializer.Serialize(snapshot, JsonOpts);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    public AramkitLeaderboardsSnapshot? LoadLeaderboardsCache()
    {
        try
        {
            string path = Path.Combine(CacheDir, LeaderboardsCacheFileName);
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(json)
                ? null
                : JsonSerializer.Deserialize<AramkitLeaderboardsSnapshot>(json, JsonOpts);
        }
        catch { return null; }
    }

    public void SaveChampionStrategiesCache(int championKey, IReadOnlyList<HeroBuildStrategy> strategies)
    {
        if (championKey <= 0 || strategies is null) return;
        try
        {
            Directory.CreateDirectory(CacheDir);
            string path = Path.Combine(CacheDir, $"strategies_{championKey}.json");
            string json = JsonSerializer.Serialize(strategies, JsonOpts);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    public List<HeroBuildStrategy>? LoadChampionStrategiesCache(int championKey)
    {
        if (championKey <= 0) return null;
        try
        {
            string path = Path.Combine(CacheDir, $"strategies_{championKey}.json");
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(json)
                ? null
                : JsonSerializer.Deserialize<List<HeroBuildStrategy>>(json, JsonOpts);
        }
        catch { return null; }
    }

    public ItemCatalogEntry? ResolveItemById(string? itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return null;
        string trimmed = itemId.Trim();
        if (!trimmed.All(char.IsDigit) || trimmed == "0") return null;

        if (Items.TryGetValue(trimmed, out ItemCatalogEntry? direct) && direct is not null)
            return direct;

        if (int.TryParse(trimmed, out int numeric) && numeric >= 10000)
        {
            string fallback = (numeric % 10000).ToString();
            if (Items.TryGetValue(fallback, out ItemCatalogEntry? fb) && fb is not null)
                return fb;
        }

        return null;
    }

    public (string Id, string Name, string? IconUrl) ResolveItemDisplay(string? tokenOrId)
    {
        if (string.IsNullOrWhiteSpace(tokenOrId))
            return (string.Empty, string.Empty, null);

        string token = tokenOrId.Trim();
        if (token.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
        {
            string name = token.Substring("name:".Length).Trim();
            if (string.IsNullOrEmpty(name)) return (string.Empty, string.Empty, null);
            if (_itemNameToId.TryGetValue(name, out string? mappedId) && !string.IsNullOrWhiteSpace(mappedId))
            {
                ItemCatalogEntry? entry = ResolveItemById(mappedId);
                return (mappedId, entry?.Name ?? name, ResolveItemIconUrl(mappedId, name, entry?.Icon));
            }
            return (string.Empty, name, null);
        }

        if (token.All(char.IsDigit))
        {
            ItemCatalogEntry? entry = ResolveItemById(token);
            if (entry is not null)
                return (token, entry.Name, ResolveItemIconUrl(token, entry.Name, entry.Icon));
            return (token, token, ResolveItemIconUrl(token, null, null));
        }

        if (_itemNameToId.TryGetValue(token, out string? idByName) && !string.IsNullOrWhiteSpace(idByName))
        {
            ItemCatalogEntry? entry = ResolveItemById(idByName);
            return (idByName, entry?.Name ?? token, ResolveItemIconUrl(idByName, token, entry?.Icon));
        }

        return (string.Empty, token, null);
    }

    public IReadOnlyList<ItemCatalogEntry> SearchItems(string? query, int limit = 24)
    {
        if (limit <= 0) return Array.Empty<ItemCatalogEntry>();
        string q = (query ?? string.Empty).Trim();
        bool hasQuery = q.Length > 0;

        IEnumerable<ItemCatalogEntry> source = hasQuery
            ? Items.Values.Where(item =>
                (!string.IsNullOrEmpty(item.Name) && item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(item.Plaintext) && item.Plaintext.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                item.Id.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
            : Items.Values.Where(item => item.Purchasable && item.GoldTotal >= 1500);

        var deduped = new Dictionary<string, ItemCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ItemCatalogEntry item in source)
        {
            string key = item.Name ?? string.Empty;
            if (key.Length == 0) continue;
            if (!deduped.TryGetValue(key, out ItemCatalogEntry? existing) || item.Id < existing.Id)
                deduped[key] = item;
        }

        IEnumerable<ItemCatalogEntry> ordered = hasQuery
            ? deduped.Values
                .OrderByDescending(i => string.Equals(i.Name, q, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(i => i.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(i => i.GoldTotal)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            : deduped.Values
                .OrderByDescending(i => i.GoldTotal)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase);

        return ordered.Take(limit).ToList();
    }
}
