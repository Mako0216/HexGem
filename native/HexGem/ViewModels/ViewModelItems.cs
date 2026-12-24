using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace HexGem.ViewModels;

public sealed class AugmentDisplayItem
{
    public string Rank { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public string PriorityStar { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string WinRateDisplay { get; set; } = string.Empty;
    public string TierDisplay { get; set; } = string.Empty;
    public string AccentColor { get; set; } = "#C8AA6E";
}

public sealed class TrapAugmentDisplayItem
{
    public string Name { get; set; } = string.Empty;
    public string Note { get; set; } = "遥测低胜率陷阱符文，建议避开";
}

public sealed class BuildItemDisplay
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public bool CanMoveLeft { get; set; }
    public bool CanMoveRight { get; set; }
    public bool IsCustomizedSlot { get; set; }
    public string BadgeNote { get; set; } = string.Empty;
}

public sealed class SkillBalanceDisplayItem
{
    public string SkillName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public sealed class ChampionListDisplayItem
{
    public string Id { get; set; } = string.Empty;
    public int Key { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public string TierDisplay { get; set; } = string.Empty;
    public string WinRateDisplay { get; set; } = string.Empty;
    public string RankDisplay { get; set; } = string.Empty;
}

public sealed class HeroBuildStrategyDisplay
{
    public string StrategyId { get; set; } = string.Empty;
    public string ArchetypeKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BadgeText { get; set; } = string.Empty;
    public string SkillOrder { get; set; } = string.Empty;
    public string WinRateDisplay { get; set; } = string.Empty;
    public string PickRateDisplay { get; set; } = string.Empty;
    public string SampleText { get; set; } = string.Empty;
    public bool IsSelected { get; set; }
    public bool IsEditorialDefault { get; set; }
    public string AccentHex { get; set; } = "#38BDF8";
    public List<BuildItemDisplay> PreviewItems { get; set; } = new();
}

public sealed class ChampionRankDisplayItem
{
    public int Key { get; set; }
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = new();
    public string RolesDisplay { get; set; } = string.Empty;
    public int Rank { get; set; }
    public string RankDisplay { get; set; } = string.Empty;
    public string Tier { get; set; } = string.Empty;
    public string TierBrushHex { get; set; } = "#94A3B8";
    public double WinRatePct { get; set; }
    public string WinRateDisplay { get; set; } = string.Empty;
    public double PickRatePct { get; set; }
    public string PickRateDisplay { get; set; } = string.Empty;
    public string BlueWinRateDisplay { get; set; } = string.Empty;
    public string RedWinRateDisplay { get; set; } = string.Empty;
    public string SampleText { get; set; } = string.Empty;
}

public sealed class AugmentRankDisplayItem
{
    public string AugmentId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public string RarityLabel { get; set; } = string.Empty;
    public string RarityHex { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public int Rank { get; set; }
    public string RankDisplay { get; set; } = string.Empty;
    public string Tier { get; set; } = string.Empty;
    public string TierBrushHex { get; set; } = "#94A3B8";
    public double WinRatePct { get; set; }
    public string WinRateDisplay { get; set; } = string.Empty;
    public double PickRatePct { get; set; }
    public string PickRateDisplay { get; set; } = string.Empty;
    public string SampleText { get; set; } = string.Empty;
}

public sealed class ItemRankDisplayItem
{
    public string ItemId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public int Rank { get; set; }
    public string RankDisplay { get; set; } = string.Empty;
    public string Tier { get; set; } = string.Empty;
    public string TierBrushHex { get; set; } = "#94A3B8";
    public double WinRatePct { get; set; }
    public string WinRateDisplay { get; set; } = string.Empty;
    public double PickRatePct { get; set; }
    public string PickRateDisplay { get; set; } = string.Empty;
    public string SampleText { get; set; } = string.Empty;
}

public sealed class FunBoardOptionDisplay
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsSelected { get; set; }
}

public sealed class FunBoardRowDisplay
{
    public int Rank { get; set; }
    public string RankDisplay { get; set; } = string.Empty;
    public string PrimaryName { get; set; } = string.Empty;
    public string SecondaryName { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string? SecondaryIconUrl { get; set; }
    public bool HasSecondaryIcon { get; set; }
    public string MetricText { get; set; } = string.Empty;
    public string SubMetricText { get; set; } = string.Empty;
    public string? TargetChampionId { get; set; }
    public bool CanJumpToHero { get; set; }
}

public sealed class SelectableItemResult
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string GoldDisplay { get; set; } = string.Empty;
    public string Plaintext { get; set; } = string.Empty;
}

public sealed class IntEqualsToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter?.ToString(), out int p) && i == p;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && int.TryParse(parameter?.ToString(), out int p) ? p : System.Windows.Data.Binding.DoNothing;
}

public sealed class IntEqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter?.ToString(), out int p) && i == p
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;
}

public sealed class StringEqualsToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter?.ToString() ?? System.Windows.Data.Binding.DoNothing : System.Windows.Data.Binding.DoNothing;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        !string.IsNullOrWhiteSpace(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;
}
