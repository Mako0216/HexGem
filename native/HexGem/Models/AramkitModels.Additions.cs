using System;
using System.Collections.Generic;

namespace HexGem.Models;

/// <summary>
/// Represents a champion entry in the ARAMKit leaderboard rankings.
/// </summary>
public sealed class AramkitChampionRankEntry
{
    public int ChampionKey { get; set; }
    public string ChampionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = new();
    public int Rank { get; set; }
    public string Tier { get; set; } = string.Empty;
    public int SampleCount { get; set; }
    public double WinRatePct { get; set; }
    public double PickRatePct { get; set; }
    public double BlueWinRatePct { get; set; }
    public double RedWinRatePct { get; set; }
}

/// <summary>
/// Represents detailed augment ranking information from ARAMKit.
/// </summary>
public sealed class AramkitAugmentRankDetail
{
    public string AugmentId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public int Rank { get; set; }
    public string Tier { get; set; } = string.Empty;
    public int SampleCount { get; set; }
    public double WinRatePct { get; set; }
    public double PickRatePct { get; set; }
    public double BlueWinRatePct { get; set; }
    public double RedWinRatePct { get; set; }
}

/// <summary>
/// Represents an item entry in the ARAMKit leaderboard rankings.
/// </summary>
public sealed class AramkitItemRankEntry
{
    public string ItemId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public int Rank { get; set; }
    public string Tier { get; set; } = string.Empty;
    public int SampleCount { get; set; }
    public double WinRatePct { get; set; }
    public double PickRatePct { get; set; }
}

/// <summary>
/// Represents a single row in an ARAMKit fun leaderboard board.
/// </summary>
public sealed class AramkitFunRow
{
    public int Rank { get; set; }
    public string PrimaryName { get; set; } = string.Empty;
    public string SecondaryName { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string? SecondaryIconUrl { get; set; }
    public string MetricText { get; set; } = string.Empty;
    public string SubMetricText { get; set; } = string.Empty;
    public string? TargetChampionId { get; set; }
}

/// <summary>
/// Represents a curated ARAMKit fun leaderboard category.
/// </summary>
public sealed class AramkitFunBoard
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string MetricHeader { get; set; } = string.Empty;
    public List<AramkitFunRow> Rows { get; set; } = new();
}

/// <summary>
/// Snapshot containing all official ARAMKit leaderboard tables.
/// </summary>
public sealed class AramkitLeaderboardsSnapshot
{
    public DateTime FetchedAtUtc { get; set; }
    public string Version { get; set; } = string.Empty;
    public string DataDate { get; set; } = string.Empty;
    public List<AramkitChampionRankEntry> Champions { get; set; } = new();
    public List<AramkitAugmentRankDetail> Augments { get; set; } = new();
    public List<AramkitItemRankEntry> Items { get; set; } = new();
    public List<AramkitFunBoard> FunBoards { get; set; } = new();
}

/// <summary>
/// Represents one build playstyle / archetype strategy for a champion.
/// </summary>
public sealed class HeroBuildStrategy
{
    public string StrategyId { get; set; } = string.Empty;
    public string ArchetypeKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BadgeText { get; set; } = string.Empty;
    public string SkillOrder { get; set; } = string.Empty;
    public double WinRatePct { get; set; }
    public double PickRatePct { get; set; }
    public int SampleCount { get; set; }
    public List<string> StarterItemIds { get; set; } = new();
    public List<string> CoreItemIds { get; set; } = new();
    public List<string> AlternativeItemIds { get; set; } = new();
    public bool IsEditorialDefault { get; set; }
}

/// <summary>
/// Persisted build strategy selection and item tweaks per champion.
/// </summary>
public sealed class HeroBuildCustomization
{
    public string ChampionId { get; set; } = string.Empty;
    public string SelectedStrategyId { get; set; } = string.Empty;
    public List<string>? CustomStarterItemIds { get; set; }
    public List<string>? CustomCoreItemIds { get; set; }
    public List<string>? CustomAlternativeItemIds { get; set; }
}
