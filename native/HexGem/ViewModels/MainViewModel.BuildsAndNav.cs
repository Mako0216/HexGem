using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using HexGem.Models;
using HexGem.Services;

namespace HexGem.ViewModels;

public sealed partial class MainViewModel
{
    public event Action<bool>? InGameOverlayVisibilityChanged;
    public event Action? RequestResetInGameOverlayPosition;

    private List<HeroBuildStrategy> _currentStrategies = new();

    private int _activeNavIndex;
    public int ActiveNavIndex
    {
        get => _activeNavIndex;
        set
        {
            if (SetField(ref _activeNavIndex, Math.Clamp(value, 0, 3)) && _activeNavIndex is 1 or 2)
                EnsureLeaderboardsCacheLoaded();
        }
    }

    private bool _overlayAutoShownByMatch;
    private bool _applyingMatchOverlayTransition;

    private bool _isInGameOverlayVisible;
    public bool IsInGameOverlayVisible
    {
        get => _isInGameOverlayVisible;
        set
        {
            if (!_applyingMatchOverlayTransition)
                _overlayAutoShownByMatch = false;

            if (SetField(ref _isInGameOverlayVisible, value))
                InGameOverlayVisibilityChanged?.Invoke(value);
        }
    }

    internal void SetOverlayVisibleFromMatchTransition(bool visible)
    {
        if (visible)
        {
            if (IsInGameOverlayVisible) return;
            _applyingMatchOverlayTransition = true;
            try
            {
                _overlayAutoShownByMatch = true;
                IsInGameOverlayVisible = true;
            }
            finally
            {
                _applyingMatchOverlayTransition = false;
            }
        }
        else
        {
            if (!_overlayAutoShownByMatch) return;
            _applyingMatchOverlayTransition = true;
            try
            {
                _overlayAutoShownByMatch = false;
                IsInGameOverlayVisible = false;
            }
            finally
            {
                _applyingMatchOverlayTransition = false;
            }
        }
    }

    public bool AutoShowInGameOverlay
    {
        get => _settings.InGameOverlayVisible;
        set
        {
            if (_settings.InGameOverlayVisible != value)
            {
                _settings.InGameOverlayVisible = value;
                _catalog.SaveSettings(_settings);
                OnPropertyChanged();
            }
        }
    }

    public string ClickThroughStatusHint => IsClickThroughLocked
        ? $"已开启鼠标穿透（按 {HotkeyLock} 或关闭下方开关恢复拖拽调整）"
        : "未锁定穿透（局内可自由拖拽或调整出装悬浮窗位置）";

    public ObservableCollection<HeroBuildStrategyDisplay> HeroBuildStrategies { get; } = new();
    public ObservableCollection<AugmentDisplayItem> HeroRecommendedAugments { get; } = new();
    public ObservableCollection<TrapAugmentDisplayItem> HeroTrapAugments { get; } = new();
    public ObservableCollection<SelectableItemResult> CustomItemSearchResults { get; } = new();

    private string _activeStrategyName = "常规推荐 · 主源";
    public string ActiveStrategyName
    {
        get => _activeStrategyName;
        set
        {
            if (SetField(ref _activeStrategyName, value))
                OnPropertyChanged(nameof(SyncedBuildBannerText));
        }
    }

    private string _activeStrategyBadge = string.Empty;
    public string ActiveStrategyBadge { get => _activeStrategyBadge; set => SetField(ref _activeStrategyBadge, value); }

    private string _heroDigestText = string.Empty;
    public string HeroDigestText { get => _heroDigestText; set => SetField(ref _heroDigestText, value); }

    private bool _isBuildCustomized;
    public bool IsBuildCustomized
    {
        get => _isBuildCustomized;
        set
        {
            if (SetField(ref _isBuildCustomized, value))
                OnPropertyChanged(nameof(SyncedBuildBannerText));
        }
    }

    public string SyncedBuildBannerText =>
        $"{ChampionName} · {ActiveStrategyName}" + (IsBuildCustomized ? "（已自定义微调）" : "");

    private string _customItemSearchQuery = string.Empty;
    public string CustomItemSearchQuery
    {
        get => _customItemSearchQuery;
        set
        {
            if (SetField(ref _customItemSearchQuery, value ?? string.Empty))
                RefreshCustomItemSearchResults(value ?? string.Empty);
        }
    }

    public bool HasStrategies => HeroBuildStrategies.Count > 0;
    public bool HasHeroAugments => HeroRecommendedAugments.Count > 0;
    public bool HasHeroTraps => HeroTrapAugments.Count > 0;
    public bool HasSkillBalanceEntries => SkillBalanceEntries.Count > 0;

    private bool _isBuildSyncHighlighted;
    public bool IsBuildSyncHighlighted { get => _isBuildSyncHighlighted; set => SetField(ref _isBuildSyncHighlighted, value); }

    public ICommand SelectNavCommand { get; private set; } = null!;
    public ICommand ResetInGameOverlayPositionCommand { get; private set; } = null!;
    public ICommand SelectBuildStrategyCommand { get; private set; } = null!;
    public ICommand PromoteToCoreItemCommand { get; private set; } = null!;
    public ICommand RemoveCoreItemCommand { get; private set; } = null!;
    public ICommand MoveCoreItemLeftCommand { get; private set; } = null!;
    public ICommand MoveCoreItemRightCommand { get; private set; } = null!;
    public ICommand AddAlternativeItemCommand { get; private set; } = null!;
    public ICommand RemoveAlternativeItemCommand { get; private set; } = null!;
    public ICommand ResetBuildCustomizationCommand { get; private set; } = null!;
    public ICommand SyncBuildToInGameCommand { get; private set; } = null!;

    private void InitializeBuildsAndNavCommands()
    {
        SelectNavCommand = new RelayCommand(param =>
        {
            int idx = param switch
            {
                int i => i,
                string s when int.TryParse(s, out int parsed) => parsed,
                _ => -1
            };
            if (idx >= 0 && idx <= 3)
            {
                ActiveNavIndex = idx;
                if (idx == 3) RefreshDiagnosticLogText();
            }
        });

        ResetInGameOverlayPositionCommand = new RelayCommand(_ => RequestResetInGameOverlayPosition?.Invoke());

        SelectBuildStrategyCommand = new RelayCommand(param =>
        {
            string? strategyId = param switch
            {
                HeroBuildStrategyDisplay d => d.StrategyId,
                string s => s,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(strategyId)) return;

            var customization = new HeroBuildCustomization
            {
                ChampionId = _selectedChampionId,
                SelectedStrategyId = strategyId!,
                CustomStarterItemIds = null,
                CustomCoreItemIds = null,
                CustomAlternativeItemIds = null
            };
            _catalog.SaveBuildCustomization(customization);
            RebuildEffectiveBuildItems();
            TriggerBuildSyncHighlight($"已切换流派「{ActiveStrategyName}」并同步至局内出装");
        });

        PromoteToCoreItemCommand = new RelayCommand(param => MutateCoreOrAltItems(param, (coreIds, altIds, itemId, itemName) =>
        {
            if (coreIds.Contains(itemId, StringComparer.OrdinalIgnoreCase)) return null;
            if (coreIds.Count >= 8)
            {
                StatusToast = "核心推荐装备最多保留 8 件，请先移除冗余装备";
                return null;
            }
            altIds.RemoveAll(x => string.Equals(x, itemId, StringComparison.OrdinalIgnoreCase));
            coreIds.Add(itemId);
            return $"已将「{itemName}」加入核心出装并同步局内";
        }, saveBoth: true));

        RemoveCoreItemCommand = new RelayCommand(param => MutateCoreOrAltItems(param, (coreIds, altIds, itemId, itemName) =>
        {
            if (coreIds.RemoveAll(x => string.Equals(x, itemId, StringComparison.OrdinalIgnoreCase)) == 0) return null;
            if (!altIds.Contains(itemId, StringComparer.OrdinalIgnoreCase))
                altIds.Insert(0, itemId);
            return $"已将「{itemName}」移至备选出装并同步局内";
        }, saveBoth: true));

        MoveCoreItemLeftCommand = new RelayCommand(param => MutateCoreOrAltItems(param, (coreIds, _, itemId, _) =>
        {
            int idx = coreIds.FindIndex(x => string.Equals(x, itemId, StringComparison.OrdinalIgnoreCase));
            if (idx <= 0) return null;
            (coreIds[idx - 1], coreIds[idx]) = (coreIds[idx], coreIds[idx - 1]);
            return string.Empty;
        }, saveBoth: false));

        MoveCoreItemRightCommand = new RelayCommand(param => MutateCoreOrAltItems(param, (coreIds, _, itemId, _) =>
        {
            int idx = coreIds.FindIndex(x => string.Equals(x, itemId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 || idx >= coreIds.Count - 1) return null;
            (coreIds[idx + 1], coreIds[idx]) = (coreIds[idx], coreIds[idx + 1]);
            return string.Empty;
        }, saveBoth: false));

        AddAlternativeItemCommand = new RelayCommand(param => MutateCoreOrAltItems(param, (coreIds, altIds, itemId, itemName) =>
        {
            if (coreIds.Contains(itemId, StringComparer.OrdinalIgnoreCase) ||
                altIds.Contains(itemId, StringComparer.OrdinalIgnoreCase))
                return null;
            altIds.Add(itemId);
            return $"已添加「{itemName}」到备选装";
        }, saveBoth: false, updateAlt: true));

        RemoveAlternativeItemCommand = new RelayCommand(param => MutateCoreOrAltItems(param, (_, altIds, itemId, itemName) =>
        {
            if (altIds.RemoveAll(x => string.Equals(x, itemId, StringComparison.OrdinalIgnoreCase)) == 0) return null;
            return $"已从备选移除「{itemName}」";
        }, saveBoth: false, updateAlt: true));

        ResetBuildCustomizationCommand = new RelayCommand(_ =>
        {
            HeroBuildStrategy? active = ResolveActiveStrategy();
            if (active is null)
            {
                _catalog.ClearBuildCustomization(_selectedChampionId);
            }
            else
            {
                _catalog.SaveBuildCustomization(new HeroBuildCustomization
                {
                    ChampionId = _selectedChampionId,
                    SelectedStrategyId = active.StrategyId
                });
            }
            RebuildEffectiveBuildItems();
            TriggerBuildSyncHighlight($"已恢复「{ActiveStrategyName}」默认出装并同步");
        });

        SyncBuildToInGameCommand = new RelayCommand(_ =>
        {
            IsInGameOverlayVisible = true;
            InGameOverlayVisibilityChanged?.Invoke(true);
            TriggerBuildSyncHighlight($"已同步并推送「{SyncedBuildBannerText}」至局内悬浮窗");
        });

        RefreshCustomItemSearchResults(string.Empty);
    }

    private void MutateCoreOrAltItems(
        object? param,
        Func<List<string>, List<string>, string, string, string?> mutator,
        bool saveBoth,
        bool updateAlt = false)
    {
        string? itemId = ExtractItemToken(param);
        if (string.IsNullOrWhiteSpace(itemId)) return;

        HeroBuildStrategy? strategy = ResolveActiveStrategy();
        if (strategy is null) return;

        HeroBuildCustomization customization = _catalog.GetBuildCustomization(_selectedChampionId)
            ?? new HeroBuildCustomization { ChampionId = _selectedChampionId, SelectedStrategyId = strategy.StrategyId };

        bool matchesActive = string.IsNullOrWhiteSpace(customization.SelectedStrategyId) ||
                             string.Equals(customization.SelectedStrategyId, strategy.StrategyId, StringComparison.OrdinalIgnoreCase);

        var coreIds = new List<string>((matchesActive ? customization.CustomCoreItemIds : null) ?? strategy.CoreItemIds);
        var altIds = new List<string>((matchesActive ? customization.CustomAlternativeItemIds : null) ?? strategy.AlternativeItemIds);

        (_, string resolvedName, _) = _catalog.ResolveItemDisplay(itemId);
        string displayName = string.IsNullOrWhiteSpace(resolvedName) ? itemId! : resolvedName;

        string? toast = mutator(coreIds, altIds, itemId!, displayName);
        if (toast is null) return;

        customization.ChampionId = _selectedChampionId;
        customization.SelectedStrategyId = strategy.StrategyId;
        if (!updateAlt || saveBoth) customization.CustomCoreItemIds = coreIds;
        if (saveBoth || updateAlt) customization.CustomAlternativeItemIds = altIds;

        _catalog.SaveBuildCustomization(customization);
        RebuildEffectiveBuildItems();
        if (!string.IsNullOrEmpty(toast))
            TriggerBuildSyncHighlight(toast);
    }

    private void TriggerBuildSyncHighlight(string toast)
    {
        StatusToast = toast;
        IsBuildSyncHighlighted = true;
        _ = Task.Delay(1400).ContinueWith(_ =>
        {
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() => IsBuildSyncHighlighted = false);
        });
    }

    internal void OnChampionSelectedForBuilds(string championId, int champKey, AramkitHeroGuide? guide)
    {
        List<HeroBuildStrategy>? cached = champKey > 0 ? _catalog.LoadChampionStrategiesCache(champKey) : null;
        List<HeroBuildStrategy> initial = cached is { Count: > 0 }
            ? EnsureEditorialIncluded(cached, guide)
            : AramkitTelemetryService.ParseHeroBuildStrategies(null, guide);

        _currentStrategies = initial;
        ApplyStrategiesAndHeroAugments(initial, guide, champKey);

        if (champKey > 0)
            _ = EnsureHeroStrategiesLoadedAsync(championId, champKey, guide);
    }

    private static List<HeroBuildStrategy> EnsureEditorialIncluded(
        List<HeroBuildStrategy> strategies,
        AramkitHeroGuide? guide)
    {
        if (strategies.Any(s => s.IsEditorialDefault) || guide?.Build.CoreItems is not { Count: > 0 })
            return strategies;

        List<HeroBuildStrategy> editorialOnly = AramkitTelemetryService.ParseHeroBuildStrategies(null, guide);
        if (editorialOnly.Count == 0) return strategies;

        var merged = new List<HeroBuildStrategy>(strategies.Count + 1) { editorialOnly[0] };
        merged.AddRange(strategies.Where(s => !s.IsEditorialDefault));
        return merged;
    }

    private async Task EnsureHeroStrategiesLoadedAsync(string championId, int champKey, AramkitHeroGuide? guide)
    {
        try
        {
            List<HeroBuildStrategy> fetched = await _aramkit.FetchHeroBuildStrategiesAsync(champKey, guide).ConfigureAwait(false);
            if (fetched.Count == 0) return;

            _catalog.SaveChampionStrategiesCache(champKey, fetched);

            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp is null) return;
            await disp.InvokeAsync(() =>
            {
                if (!string.Equals(_selectedChampionId, championId, StringComparison.OrdinalIgnoreCase))
                    return;
                _currentStrategies = fetched;
                ApplyStrategiesAndHeroAugments(fetched, guide, champKey);
            });
        }
        catch { }
    }

    private void ApplyStrategiesAndHeroAugments(
        IReadOnlyList<HeroBuildStrategy> strategies,
        AramkitHeroGuide? guide,
        int champKey)
    {
        HeroDigestText = guide?.Digest ?? string.Empty;
        RebuildHeroAugmentDetails(guide, champKey);
        RebuildEffectiveBuildItems();
    }

    private HeroBuildStrategy? ResolveActiveStrategy()
    {
        if (_currentStrategies.Count == 0) return null;
        HeroBuildCustomization? customization = _catalog.GetBuildCustomization(_selectedChampionId);
        if (!string.IsNullOrWhiteSpace(customization?.SelectedStrategyId))
        {
            HeroBuildStrategy? match = _currentStrategies.FirstOrDefault(s =>
                string.Equals(s.StrategyId, customization.SelectedStrategyId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return _currentStrategies[0];
    }

    internal void RebuildEffectiveBuildItems()
    {
        TelemetryStartingItems.Clear();
        CoreBuildItems.Clear();
        AlternativeItems.Clear();

        HeroBuildCustomization? customization = _catalog.GetBuildCustomization(_selectedChampionId);
        HeroBuildStrategy? active = ResolveActiveStrategy();

        RebuildStrategyCards(active?.StrategyId);

        if (active is null)
        {
            ActiveStrategyName = "常规推荐 · 主源";
            ActiveStrategyBadge = string.Empty;
            IsBuildCustomized = false;
            OnPropertyChanged(nameof(SyncedBuildBannerText));
            return;
        }

        bool customizationForThisStrategy = customization is not null &&
            (string.IsNullOrWhiteSpace(customization.SelectedStrategyId) ||
             string.Equals(customization.SelectedStrategyId, active.StrategyId, StringComparison.OrdinalIgnoreCase));

        bool hasCustomLists = customizationForThisStrategy &&
            (customization!.CustomStarterItemIds is not null ||
             customization.CustomCoreItemIds is not null ||
             customization.CustomAlternativeItemIds is not null);

        List<string> starterIds = (hasCustomLists ? customization!.CustomStarterItemIds : null) ?? active.StarterItemIds;
        List<string> coreIds = (hasCustomLists ? customization!.CustomCoreItemIds : null) ?? active.CoreItemIds;
        List<string> altIds = (hasCustomLists ? customization!.CustomAlternativeItemIds : null) ?? active.AlternativeItemIds;

        PopulateBuildCollection(TelemetryStartingItems, starterIds, hasCustomLists, isCore: false);
        PopulateBuildCollection(CoreBuildItems, coreIds, hasCustomLists, isCore: true);
        PopulateBuildCollection(AlternativeItems, altIds, hasCustomLists, isCore: false);

        ActiveStrategyName = active.Name;
        ActiveStrategyBadge = active.BadgeText;
        if (!string.IsNullOrWhiteSpace(active.SkillOrder))
            SkillOrder = active.SkillOrder;

        IsBuildCustomized = hasCustomLists;
        OnPropertyChanged(nameof(SyncedBuildBannerText));
    }

    private void RebuildStrategyCards(string? selectedStrategyId)
    {
        HeroBuildStrategies.Clear();
        foreach (HeroBuildStrategy s in _currentStrategies)
        {
            bool selected = string.Equals(s.StrategyId, selectedStrategyId, StringComparison.OrdinalIgnoreCase);
            var preview = s.CoreItemIds
                .Take(6)
                .Select(token =>
                {
                    (string id, string name, string? icon) = _catalog.ResolveItemDisplay(token);
                    return new BuildItemDisplay { Id = id, Name = name, IconUrl = icon };
                })
                .ToList();

            HeroBuildStrategies.Add(new HeroBuildStrategyDisplay
            {
                StrategyId = s.StrategyId,
                ArchetypeKey = s.ArchetypeKey,
                Name = s.Name,
                BadgeText = s.BadgeText,
                SkillOrder = string.IsNullOrWhiteSpace(s.SkillOrder) ? "-" : s.SkillOrder,
                WinRateDisplay = s.WinRatePct > 0 ? $"{s.WinRatePct:F1}%" : "--",
                PickRateDisplay = s.PickRatePct > 0 ? $"{s.PickRatePct:F1}%" : "--",
                SampleText = s.SampleCount > 0 ? FormatSampleCount(s.SampleCount) : "主源推荐",
                IsSelected = selected,
                IsEditorialDefault = s.IsEditorialDefault,
                AccentHex = selected ? "#0AC8B9" : (s.IsEditorialDefault ? "#F59E0B" : "#38BDF8"),
                PreviewItems = preview
            });
        }
        OnPropertyChanged(nameof(HasStrategies));
    }

    private void PopulateBuildCollection(
        ObservableCollection<BuildItemDisplay> target,
        IReadOnlyList<string> tokens,
        bool isCustomized,
        bool isCore)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            (string id, string name, string? iconUrl) = _catalog.ResolveItemDisplay(token);
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(id)) continue;

            string resolvedId = string.IsNullOrWhiteSpace(id) ? token : id;
            target.Add(new BuildItemDisplay
            {
                Id = resolvedId,
                Name = string.IsNullOrWhiteSpace(name) ? token : name,
                IconUrl = iconUrl,
                IsCustomizedSlot = isCustomized,
                CanMoveLeft = isCore && i > 0,
                CanMoveRight = isCore && i < tokens.Count - 1
            });
        }
    }

    internal void RebuildHeroAugmentDetails(AramkitHeroGuide? guide, int champKey)
    {
        HeroRecommendedAugments.Clear();
        HeroTrapAugments.Clear();

        IReadOnlyDictionary<string, HeroAugmentStatEntry> stats = champKey > 0
            ? _catalog.GetHeroAugmentStats(champKey)
            : new Dictionary<string, HeroAugmentStatEntry>();

        if (guide?.Augments is not null)
        {
            foreach (AramkitAugmentGroup group in guide.Augments)
            {
                foreach (AramkitAugment aug in group.Augments)
                {
                    if (string.IsNullOrWhiteSpace(aug.Name)) continue;

                    HeroAugmentStatEntry? heroStat = null;
                    if (!string.IsNullOrWhiteSpace(aug.Id))
                        stats.TryGetValue(aug.Id, out heroStat);
                    heroStat ??= stats.TryGetValue(aug.Name, out HeroAugmentStatEntry? byName) ? byName : null;

                    string? globalWr = _catalog.AugmentsByName.TryGetValue(aug.Name, out AugmentCatalogEntry? catAug)
                        ? catAug.GlobalWinRate
                        : null;

                    string wrDisplay = heroStat is { WinRatePct: > 0 }
                        ? $"{heroStat.WinRatePct:F1}%"
                        : (globalWr ?? "--");

                    string rarityColor = group.Tier.Contains("棱彩", StringComparison.Ordinal) ? "#C084FC"
                        : group.Tier.Contains("金", StringComparison.Ordinal) ? "#FBBF24"
                        : "#94A3B8";

                    HeroRecommendedAugments.Add(new AugmentDisplayItem
                    {
                        Rank = aug.Rank ?? string.Empty,
                        Name = aug.Name,
                        Rarity = group.Tier,
                        PriorityStar = aug.IsStarred ? "★" : string.Empty,
                        Note = aug.Note ?? string.Empty,
                        IconUrl = _catalog.ResolveAugmentIconUrl(aug.Id, aug.Name, aug.ImageUrl),
                        WinRateDisplay = wrDisplay,
                        AccentColor = rarityColor
                    });
                }
            }
        }

        if (guide?.TrapAugments is not null)
        {
            foreach (string trap in guide.TrapAugments)
            {
                if (!string.IsNullOrWhiteSpace(trap))
                    HeroTrapAugments.Add(new TrapAugmentDisplayItem { Name = trap });
            }
        }

        OnPropertyChanged(nameof(HasHeroAugments));
        OnPropertyChanged(nameof(HasHeroTraps));
    }

    private void RefreshCustomItemSearchResults(string query)
    {
        CustomItemSearchResults.Clear();
        foreach (ItemCatalogEntry e in _catalog.SearchItems(query, 18))
        {
            string idStr = e.Id.ToString();
            CustomItemSearchResults.Add(new SelectableItemResult
            {
                Id = idStr,
                Name = e.Name,
                IconUrl = _catalog.ResolveItemIconUrl(idStr, e.Name, e.Icon),
                GoldDisplay = e.GoldTotal > 0 ? $"{e.GoldTotal}g" : string.Empty,
                Plaintext = e.Plaintext
            });
        }
    }

    private static string? ExtractItemToken(object? param) => param switch
    {
        BuildItemDisplay b => !string.IsNullOrWhiteSpace(b.Id) ? b.Id : (!string.IsNullOrWhiteSpace(b.Name) ? $"name:{b.Name}" : null),
        SelectableItemResult s => !string.IsNullOrWhiteSpace(s.Id) ? s.Id : null,
        string str when !string.IsNullOrWhiteSpace(str) => str.Trim(),
        int i when i > 0 => i.ToString(),
        _ => null
    };
}
