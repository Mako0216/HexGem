using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace HexGem.Models;

public sealed class AramkitHeroGuide
{
    public string ChampionId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ChampionName { get; set; } = string.Empty;
    public string ChampionTitle { get; set; } = string.Empty;
    public AramkitHeaderStats Header { get; set; } = new();
    public string Digest { get; set; } = string.Empty;
    public AramkitBuild Build { get; set; } = new();
    public List<AramkitBalanceEntry> Balance { get; set; } = new();
    public List<AramkitAugmentGroup> Augments { get; set; } = new();
    public AramkitTelemetry Telemetry { get; set; } = new();
    public List<string> TrapAugments { get; set; } = new();
}

public sealed class AramkitHeaderStats
{
    public int? Rank { get; set; }
    public string Tier { get; set; } = string.Empty;
    public string WinRate { get; set; } = string.Empty;
    public string PickRate { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public Dictionary<string, string> BalanceModifiers { get; set; } = new();
}

public sealed class AramkitBuild
{
    public string SkillOrder { get; set; } = string.Empty;
    public List<AramkitItem> CoreItems { get; set; } = new();
    public List<AramkitItem> AlternativeItems { get; set; } = new();
}

public sealed class AramkitItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
}

public sealed class AramkitBalanceEntry
{
    public string Ability { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed class AramkitAugmentGroup
{
    public string Tier { get; set; } = string.Empty;
    public List<AramkitAugment> Augments { get; set; } = new();
}

public sealed class AramkitAugment
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? Rank { get; set; }
    public bool IsStarred { get; set; }
    public string? Note { get; set; }
}

public sealed class AramkitTelemetry
{
    public List<AramkitTelemetryRow> BestCoreBuild { get; set; } = new();
    public List<AramkitItem> HighWinrateCore { get; set; } = new();
    public List<AramkitItem> StartingItems { get; set; } = new();
    public List<AramkitAugmentPerformance> AugmentPerformance { get; set; } = new();
}

public sealed class AramkitTelemetryRow
{
    public List<string> Cells { get; set; } = new();
}

public sealed class AramkitAugmentPerformance
{
    public string Rank { get; set; } = string.Empty;
    public string AugmentName { get; set; } = string.Empty;
    public string AugmentId { get; set; } = string.Empty;
    public string Tier { get; set; } = string.Empty;
    public string WinRate { get; set; } = string.Empty;
    public string PickRate { get; set; } = string.Empty;
}

public sealed class AramkitTierListEntry
{
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Tier { get; set; }
    public string? WinRate { get; set; }
    public int? Rank { get; set; }
}

public sealed record HeroAugmentStatEntry(
    string AugmentId,
    string AugmentName,
    string? Rarity,
    double WinRatePct,
    double PickRatePct,
    int Games,
    bool IsLowSample);

public sealed record HeroAugmentMetaEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("rarity")] string Rarity);

public sealed record HeroStatMetaEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("games")] int Games,
    [property: JsonPropertyName("winRate")] double WinRate);

public sealed class HeroAugmentBundle
{
    [JsonPropertyName("patch")]
    public string Patch { get; set; } = string.Empty;

    [JsonPropertyName("seq")]
    public int Seq { get; set; }

    [JsonPropertyName("snapshotAt")]
    public string SnapshotAt { get; set; } = string.Empty;

    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    [JsonPropertyName("augments")]
    public Dictionary<string, HeroAugmentMetaEntry> Augments { get; set; } = new();

    [JsonPropertyName("heroes")]
    public Dictionary<string, HeroStatMetaEntry> Heroes { get; set; } = new();

    /// <summary>
    /// heroKey -> augmentId -> [winRatePct, pickRatePct, games, lowSample(0|1)].
    /// </summary>
    [JsonPropertyName("heroAugments")]
    public Dictionary<string, Dictionary<string, double[]>> HeroAugments { get; set; } = new();
}

public sealed class AugmentComboPair
{
    [JsonPropertyName("a")]
    public string A { get; set; } = string.Empty;

    [JsonPropertyName("b")]
    public string B { get; set; } = string.Empty;

    [JsonPropertyName("wr")]
    public double Wr { get; set; }

    [JsonPropertyName("pr")]
    public double Pr { get; set; }

    [JsonPropertyName("delta")]
    public double Delta { get; set; }

    [JsonPropertyName("n")]
    public int N { get; set; }

    [JsonPropertyName("soul")]
    public bool Soul { get; set; }
}

public sealed class AugmentComboMetaEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("rarity")]
    public string Rarity { get; set; } = string.Empty;

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;
}

public sealed class AugmentCombosBundle
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("dataDate")]
    public string DataDate { get; set; } = string.Empty;

    [JsonPropertyName("buildTimeUnixMs")]
    public long BuildTimeUnixMs { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    [JsonPropertyName("augments")]
    public Dictionary<string, AugmentComboMetaEntry> Augments { get; set; } = new();

    [JsonPropertyName("globalCombos")]
    public List<AugmentComboPair> GlobalCombos { get; set; } = new();

    [JsonPropertyName("heroCombos")]
    public Dictionary<string, List<AugmentComboPair>> HeroCombos { get; set; } = new();
}

public sealed record MatchedAugmentCombo(
    string PartnerId,
    string PartnerName,
    double ComboWinRatePct,
    double DeltaPct,
    bool IsHeroSpecific,
    string? EffectSummary,
    int SampleGames);

public sealed record AramkitGlobalAugmentStat(
    string AugmentId,
    string Name,
    string WinRateText,
    string? PickRateText,
    string? Tier);
