using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using HexGem.Models;
using HexGem.Services;

namespace HexGem.ViewModels;

public sealed partial class MainViewModel
{
    private AramkitLeaderboardsSnapshot? _leaderboardsSnapshot;

    private int _activeLeaderboardSubTab;
    public int ActiveLeaderboardSubTab
    {
        get => _activeLeaderboardSubTab;
        set => SetField(ref _activeLeaderboardSubTab, Math.Clamp(value, 0, 3));
    }

    private string _leaderboardSearchText = string.Empty;
    public string LeaderboardSearchText
    {
        get => _leaderboardSearchText;
        set
        {
            if (SetField(ref _leaderboardSearchText, value ?? string.Empty))
                RebuildLeaderboardCollections();
        }
    }

    private string _selectedRoleFilter = "ALL";
    public string SelectedRoleFilter
    {
        get => _selectedRoleFilter;
        set
        {
            if (SetField(ref _selectedRoleFilter, string.IsNullOrWhiteSpace(value) ? "ALL" : value))
                RebuildLeaderboardCollections();
        }
    }

    private string _selectedSortMode = "rank";
    public string SelectedSortMode
    {
        get => _selectedSortMode;
        set
        {
            if (SetField(ref _selectedSortMode, string.IsNullOrWhiteSpace(value) ? "rank" : value))
                RebuildLeaderboardCollections();
        }
    }

    private string _selectedFunBoardKey = "hiddenGems";
    public string SelectedFunBoardKey
    {
        get => _selectedFunBoardKey;
        set
        {
            if (SetField(ref _selectedFunBoardKey, value ?? "hiddenGems"))
            {
                UpdateSelectedFunBoardMeta();
                RebuildFunBoardOptions();
                RebuildFunBoardRows();
            }
        }
    }

    private string _selectedFunBoardTitle = string.Empty;
    public string SelectedFunBoardTitle { get => _selectedFunBoardTitle; private set => SetField(ref _selectedFunBoardTitle, value); }

    private string _selectedFunBoardDescription = string.Empty;
    public string SelectedFunBoardDescription { get => _selectedFunBoardDescription; private set => SetField(ref _selectedFunBoardDescription, value); }

    private string _selectedFunBoardMetricHeader = string.Empty;
    public string SelectedFunBoardMetricHeader { get => _selectedFunBoardMetricHeader; private set => SetField(ref _selectedFunBoardMetricHeader, value); }

    private string _leaderboardsMetaText = "ARAMKit 榜单待同步";
    public string LeaderboardsMetaText { get => _leaderboardsMetaText; private set => SetField(ref _leaderboardsMetaText, value); }

    private bool _isLeaderboardsLoading;
    public bool IsLeaderboardsLoading { get => _isLeaderboardsLoading; private set => SetField(ref _isLeaderboardsLoading, value); }

    public bool HasChampionRankings => ChampionRankings.Count > 0;
    public bool HasAugmentRankings => AugmentRankings.Count > 0;
    public bool HasItemRankings => ItemRankings.Count > 0;

    public ObservableCollection<ChampionRankDisplayItem> ChampionRankings { get; } = new();
    public ObservableCollection<AugmentRankDisplayItem> AugmentRankings { get; } = new();
    public ObservableCollection<ItemRankDisplayItem> ItemRankings { get; } = new();
    public ObservableCollection<FunBoardOptionDisplay> FunBoardOptions { get; } = new();
    public ObservableCollection<FunBoardRowDisplay> CurrentFunBoardRows { get; } = new();

    public ICommand SelectLeaderboardSubTabCommand { get; private set; } = null!;
    public ICommand SetRoleFilterCommand { get; private set; } = null!;
    public ICommand SetSortModeCommand { get; private set; } = null!;
    public ICommand SelectFunBoardCommand { get; private set; } = null!;
    public ICommand JumpToChampionCommand { get; private set; } = null!;
    public ICommand RefreshLeaderboardsCommand { get; private set; } = null!;

    private void InitializeLeaderboardsCommands()
    {
        SelectLeaderboardSubTabCommand = new RelayCommand(param =>
        {
            int idx = param switch
            {
                int i => i,
                string s when int.TryParse(s, out int parsed) => parsed,
                _ => -1
            };
            if (idx >= 0 && idx <= 3) ActiveLeaderboardSubTab = idx;
        });

        SetRoleFilterCommand = new RelayCommand(param =>
        {
            if (param is string s && !string.IsNullOrWhiteSpace(s))
                SelectedRoleFilter = s.Trim();
        });

        SetSortModeCommand = new RelayCommand(param =>
        {
            if (param is string s && !string.IsNullOrWhiteSpace(s))
                SelectedSortMode = s.Trim();
        });

        SelectFunBoardCommand = new RelayCommand(param =>
        {
            string? key = param switch
            {
                string s => s,
                FunBoardOptionDisplay opt => opt.Key,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(key))
                SelectedFunBoardKey = key!;
        });

        JumpToChampionCommand = new AsyncRelayCommand(async param =>
        {
            string? champId = param switch
            {
                ChampionRankDisplayItem c => c.Id,
                FunBoardRowDisplay f => f.TargetChampionId,
                string s => s,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(champId)) return;
            ActiveNavIndex = 0;
            await SelectChampionAsync(champId!);
        });

        RefreshLeaderboardsCommand = new AsyncRelayCommand(_ => RefreshLeaderboardsAsync());
    }

    private bool _leaderboardsCacheLoaded;

    internal void EnsureLeaderboardsCacheLoaded()
    {
        if (_leaderboardsCacheLoaded) return;
        _leaderboardsCacheLoaded = true;
        LoadCachedLeaderboards();
    }

    private void LoadCachedLeaderboards()
    {
        try
        {
            AramkitLeaderboardsSnapshot? cached = _catalog.LoadLeaderboardsCache();
            if (cached is not null)
            {
                _leaderboardsSnapshot = cached;
                ApplySnapshotToCollections(cached);
                return;
            }
        }
        catch { }

        // Fallback: seed initial champion rankings from local catalog + cached tierlist
        var fallbackChamps = _catalog.Champions.Select((c, idx) =>
        {
            _tierListMap.TryGetValue(c.Id.ToLowerInvariant(), out AramkitTierListEntry? t);
            HeroStatMetaEntry? meta = _catalog.GetHeroStatMeta(c.Key);
            double? parsedTierWr = t?.WinRate is not null ? AugmentMatcher.ParsePercent(t.WinRate) : null;
            double wrPct = parsedTierWr is > 0 ? parsedTierWr.Value : (meta?.WinRate ?? 0.0);
            return new AramkitChampionRankEntry
            {
                ChampionKey = c.Key,
                ChampionId = c.Id,
                Name = c.Name,
                Title = c.Title,
                IconUrl = c.Icon,
                Roles = c.Tags.ToList(),
                Rank = t?.Rank ?? (idx + 1),
                Tier = t?.Tier ?? "-",
                WinRatePct = wrPct,
                SampleCount = meta?.Games ?? 0
            };
        }).ToList();

        _leaderboardsSnapshot = new AramkitLeaderboardsSnapshot
        {
            Version = "离线缓存",
            Champions = fallbackChamps
        };
        ApplySnapshotToCollections(_leaderboardsSnapshot);
    }

    internal async Task RefreshLeaderboardsAsync(CancellationToken ct = default)
    {
        if (IsLeaderboardsLoading) return;
        IsLeaderboardsLoading = true;
        try
        {
            AramkitLeaderboardsSnapshot? snapshot = await _aramkit.FetchLeaderboardsSnapshotAsync(
                _catalog.Champions,
                _catalog.Items,
                (itemId, itemName, raw) => _catalog.ResolveItemIconUrl(itemId, itemName, raw),
                (augId, augName, raw) => _catalog.ResolveAugmentIconUrl(augId, augName, raw),
                ct).ConfigureAwait(false);

            if (snapshot is null) return;
            _catalog.SaveLeaderboardsCache(snapshot);
            _leaderboardsSnapshot = snapshot;

            var disp = System.Windows.Application.Current?.Dispatcher;
            if (disp is not null && !disp.CheckAccess())
                await disp.InvokeAsync(() => ApplySnapshotAndTierMap(snapshot));
            else
                ApplySnapshotAndTierMap(snapshot);
        }
        catch { }
        finally
        {
            IsLeaderboardsLoading = false;
        }
    }

    private void ApplySnapshotAndTierMap(AramkitLeaderboardsSnapshot snapshot)
    {
        foreach (AramkitChampionRankEntry entry in snapshot.Champions)
        {
            if (string.IsNullOrWhiteSpace(entry.ChampionId)) continue;
            string slug = entry.ChampionId.ToLowerInvariant();
            _tierListMap[slug] = new AramkitTierListEntry
            {
                Slug = slug,
                Name = entry.Name,
                Tier = entry.Tier,
                WinRate = $"{entry.WinRatePct:F1}%",
                Rank = entry.Rank
            };
        }
        RebuildChampionList();
        ApplySnapshotToCollections(snapshot);
    }

    private void ApplySnapshotToCollections(AramkitLeaderboardsSnapshot snapshot)
    {
        UpdateMetaText();
        RebuildLeaderboardCollections();
    }

    private void UpdateMetaText()
    {
        if (_leaderboardsSnapshot is null)
        {
            LeaderboardsMetaText = "ARAMKit 数据待同步";
            return;
        }
        string ver = string.IsNullOrWhiteSpace(_leaderboardsSnapshot.Version) ? "离线" : $"v{_leaderboardsSnapshot.Version}";
        string dateTag = string.IsNullOrWhiteSpace(_leaderboardsSnapshot.DataDate) ? string.Empty : $" · {_leaderboardsSnapshot.DataDate}";
        LeaderboardsMetaText = $"ARAMKit {ver}{dateTag} · 英雄 {_leaderboardsSnapshot.Champions.Count} · 海克斯 {_leaderboardsSnapshot.Augments.Count} · 装备 {_leaderboardsSnapshot.Items.Count}";
    }

    private void RebuildLeaderboardCollections()
    {
        ChampionRankings.Clear();
        AugmentRankings.Clear();
        ItemRankings.Clear();

        AramkitLeaderboardsSnapshot? snapshot = _leaderboardsSnapshot;
        if (snapshot is null)
        {
            OnPropertyChanged(nameof(HasChampionRankings));
            OnPropertyChanged(nameof(HasAugmentRankings));
            OnPropertyChanged(nameof(HasItemRankings));
            return;
        }

        string search = (_leaderboardSearchText ?? string.Empty).Trim();
        string roleFilter = _selectedRoleFilter ?? "ALL";
        string sortMode = _selectedSortMode ?? "rank";

        HashSet<string>? matchedIds = search.Length > 0
            ? new HashSet<string>(_catalog.Search(search).Select(c => c.Id), StringComparer.OrdinalIgnoreCase)
            : null;

        IEnumerable<AramkitChampionRankEntry> champs = snapshot.Champions;
        if (matchedIds is not null)
        {
            champs = champs.Where(c =>
                matchedIds.Contains(c.ChampionId) ||
                c.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.ChampionId.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(roleFilter, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            champs = champs.Where(c => c.Roles.Any(r => string.Equals(r, roleFilter, StringComparison.OrdinalIgnoreCase)));
        }

        champs = sortMode switch
        {
            "winrate" => champs.OrderByDescending(c => c.WinRatePct),
            "pickrate" => champs.OrderByDescending(c => c.PickRatePct),
            _ => champs.OrderBy(c => c.Rank <= 0 ? int.MaxValue : c.Rank)
        };

        int displayRank = 1;
        foreach (AramkitChampionRankEntry c in champs)
        {
            int rank = c.Rank > 0 ? c.Rank : displayRank;
            ChampionRankings.Add(new ChampionRankDisplayItem
            {
                Key = c.ChampionKey,
                Id = c.ChampionId,
                Name = c.Name,
                Title = c.Title,
                IconUrl = string.IsNullOrWhiteSpace(c.IconUrl) ? (_catalog.FindByIdentifier(c.ChampionId)?.Icon ?? string.Empty) : c.IconUrl,
                Roles = c.Roles.ToList(),
                RolesDisplay = FormatRoles(c.Roles),
                Rank = rank,
                RankDisplay = $"#{rank}",
                Tier = string.IsNullOrWhiteSpace(c.Tier) ? "-" : c.Tier,
                TierBrushHex = TierColorHex(c.Tier),
                WinRatePct = c.WinRatePct,
                WinRateDisplay = c.WinRatePct > 0 ? $"{c.WinRatePct:F2}%" : "--",
                PickRatePct = c.PickRatePct,
                PickRateDisplay = c.PickRatePct > 0 ? $"{c.PickRatePct:F1}%" : "--",
                BlueWinRateDisplay = c.BlueWinRatePct > 0 ? $"{c.BlueWinRatePct:F1}%" : "--",
                RedWinRateDisplay = c.RedWinRatePct > 0 ? $"{c.RedWinRatePct:F1}%" : "--",
                SampleText = FormatSampleCount(c.SampleCount)
            });
            displayRank++;
        }

        IEnumerable<AramkitAugmentRankDetail> augs = snapshot.Augments;
        if (search.Length > 0)
        {
            augs = augs.Where(a =>
                a.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                a.Summary.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                a.AugmentId.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        augs = sortMode switch
        {
            "winrate" => augs.OrderByDescending(a => a.WinRatePct),
            "pickrate" => augs.OrderByDescending(a => a.PickRatePct),
            _ => augs.OrderBy(a => a.Rank <= 0 ? int.MaxValue : a.Rank)
        };

        displayRank = 1;
        foreach (AramkitAugmentRankDetail a in augs)
        {
            int rank = a.Rank > 0 ? a.Rank : displayRank;
            (string rLabel, string rHex) = RarityInfo(a.Rarity);
            AugmentRankings.Add(new AugmentRankDisplayItem
            {
                AugmentId = a.AugmentId,
                Name = a.Name,
                Rarity = a.Rarity,
                RarityLabel = rLabel,
                RarityHex = rHex,
                Summary = a.Summary,
                IconUrl = a.IconUrl ?? _catalog.ResolveAugmentIconUrl(a.AugmentId, a.Name, null),
                Rank = rank,
                RankDisplay = $"#{rank}",
                Tier = string.IsNullOrWhiteSpace(a.Tier) ? "-" : a.Tier,
                TierBrushHex = TierColorHex(a.Tier),
                WinRatePct = a.WinRatePct,
                WinRateDisplay = a.WinRatePct > 0 ? $"{a.WinRatePct:F2}%" : "--",
                PickRatePct = a.PickRatePct,
                PickRateDisplay = a.PickRatePct > 0 ? $"{a.PickRatePct:F2}%" : "--",
                SampleText = FormatSampleCount(a.SampleCount)
            });
            displayRank++;
        }

        IEnumerable<AramkitItemRankEntry> items = snapshot.Items;
        if (search.Length > 0)
        {
            items = items.Where(i =>
                i.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.ItemId.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        items = sortMode switch
        {
            "winrate" => items.OrderByDescending(i => i.WinRatePct),
            "pickrate" => items.OrderByDescending(i => i.PickRatePct),
            _ => items.OrderBy(i => i.Rank <= 0 ? int.MaxValue : i.Rank)
        };

        displayRank = 1;
        foreach (AramkitItemRankEntry it in items)
        {
            int rank = it.Rank > 0 ? it.Rank : displayRank;
            ItemRankings.Add(new ItemRankDisplayItem
            {
                ItemId = it.ItemId,
                Name = it.Name,
                IconUrl = it.IconUrl ?? _catalog.ResolveItemIconUrl(it.ItemId, it.Name, null),
                Rank = rank,
                RankDisplay = $"#{rank}",
                Tier = string.IsNullOrWhiteSpace(it.Tier) ? "-" : it.Tier,
                TierBrushHex = TierColorHex(it.Tier),
                WinRatePct = it.WinRatePct,
                WinRateDisplay = it.WinRatePct > 0 ? $"{it.WinRatePct:F2}%" : "--",
                PickRatePct = it.PickRatePct,
                PickRateDisplay = it.PickRatePct > 0 ? $"{it.PickRatePct:F2}%" : "--",
                SampleText = FormatSampleCount(it.SampleCount)
            });
            displayRank++;
        }

        if (snapshot.FunBoards.Count > 0 &&
            !snapshot.FunBoards.Any(b => string.Equals(b.Key, _selectedFunBoardKey, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedFunBoardKey = snapshot.FunBoards[0].Key;
        }

        RebuildFunBoardOptions();
        UpdateSelectedFunBoardMeta();
        RebuildFunBoardRows();

        OnPropertyChanged(nameof(HasChampionRankings));
        OnPropertyChanged(nameof(HasAugmentRankings));
        OnPropertyChanged(nameof(HasItemRankings));
    }

    private void RebuildFunBoardOptions()
    {
        FunBoardOptions.Clear();
        if (_leaderboardsSnapshot?.FunBoards is null) return;

        foreach (AramkitFunBoard board in _leaderboardsSnapshot.FunBoards)
        {
            FunBoardOptions.Add(new FunBoardOptionDisplay
            {
                Key = board.Key,
                Title = board.Title,
                Description = board.Description,
                IsSelected = string.Equals(board.Key, _selectedFunBoardKey, StringComparison.OrdinalIgnoreCase)
            });
        }
    }

    private void UpdateSelectedFunBoardMeta()
    {
        AramkitFunBoard? board = _leaderboardsSnapshot?.FunBoards.FirstOrDefault(b =>
            string.Equals(b.Key, _selectedFunBoardKey, StringComparison.OrdinalIgnoreCase));

        SelectedFunBoardTitle = board?.Title ?? string.Empty;
        SelectedFunBoardDescription = board?.Description ?? string.Empty;
        SelectedFunBoardMetricHeader = board?.MetricHeader ?? string.Empty;
    }

    private void RebuildFunBoardRows()
    {
        CurrentFunBoardRows.Clear();
        AramkitFunBoard? board = _leaderboardsSnapshot?.FunBoards.FirstOrDefault(b =>
            string.Equals(b.Key, _selectedFunBoardKey, StringComparison.OrdinalIgnoreCase));
        if (board?.Rows is null) return;

        string search = (_leaderboardSearchText ?? string.Empty).Trim();
        IEnumerable<AramkitFunRow> rows = board.Rows;
        if (search.Length > 0)
        {
            rows = rows.Where(r =>
                r.PrimaryName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                r.SecondaryName.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        int fallbackRank = 1;
        foreach (AramkitFunRow r in rows)
        {
            int rank = r.Rank > 0 ? r.Rank : fallbackRank;
            CurrentFunBoardRows.Add(new FunBoardRowDisplay
            {
                Rank = rank,
                RankDisplay = $"#{rank}",
                PrimaryName = r.PrimaryName,
                SecondaryName = r.SecondaryName,
                IconUrl = r.IconUrl,
                SecondaryIconUrl = r.SecondaryIconUrl,
                HasSecondaryIcon = !string.IsNullOrWhiteSpace(r.SecondaryIconUrl),
                MetricText = r.MetricText,
                SubMetricText = r.SubMetricText,
                TargetChampionId = r.TargetChampionId,
                CanJumpToHero = !string.IsNullOrWhiteSpace(r.TargetChampionId)
            });
            fallbackRank++;
        }
    }

    private static string TierColorHex(string? tier) => (tier ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "S" or "S+" => "#F59E0B",
        "A" => "#38BDF8",
        "B" => "#34D399",
        "C" => "#A78BFA",
        _ => "#94A3B8"
    };

    private static (string Label, string ColorHex) RarityInfo(string? rarity)
    {
        string r = (rarity ?? string.Empty).Trim();
        if (r.Equals("prismatic", StringComparison.OrdinalIgnoreCase) || r.Contains("棱彩", StringComparison.Ordinal))
            return ("棱彩", "#C084FC");
        if (r.Equals("gold", StringComparison.OrdinalIgnoreCase) || r.Contains("金色", StringComparison.Ordinal))
            return ("金色", "#FBBF24");
        return ("银色", "#CBD5E1");
    }

    private static string FormatRoles(IReadOnlyList<string> roles)
    {
        if (roles.Count == 0) return string.Empty;
        return string.Join(" · ", roles.Select(r => r switch
        {
            "Fighter" => "战士",
            "Mage" => "法师",
            "Tank" => "坦克",
            "Assassin" => "刺客",
            "Marksman" => "射手",
            "Support" => "辅助",
            _ => r
        }));
    }

    private static string FormatSampleCount(int n) => n <= 0 ? "-" :
        n >= 10000 ? $"{n / 10000.0:F1}万场" : $"{n:N0}场";
}
