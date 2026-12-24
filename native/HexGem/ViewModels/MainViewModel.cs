using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using HexGem.Models;
using HexGem.Services;

namespace HexGem.ViewModels;

public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan GuideMaxAge = TimeSpan.FromHours(4);

    private readonly CatalogService _catalog;
    private readonly AramkitTelemetryService _aramkit = new();
    private readonly AugmentScreenOcrService _ocrService = new();
    private readonly Dictionary<string, AramkitTierListEntry> _tierListMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly ClientSettings _settings;
    private readonly DispatcherTimer _augmentScanTimer;
    private readonly DispatcherTimer _clickWatchTimer;

    private CancellationTokenSource? _pollCts;
    private CancellationTokenSource? _ocrCts;
    private string _selectedChampionId = "Yasuo";
    private string? _lastDetectedChampionId;
    private AramkitHeroGuide? _currentGuide;
    private int _startupSyncStarted;
    private bool _isInGame;
    private bool _wasInGameForReset;
    private double _lastLiveGameTime = -1;
    private bool _hasGameWindow;
    private bool _isAugmentOverlayVisible;
    private System.Drawing.Rectangle _lastDetectedCanvasBounds;
    private IReadOnlyList<string?> _lastRenderedCardNames = Array.Empty<string?>();
    private IReadOnlyList<double?> _lastRenderedCenterXRatios = Array.Empty<double?>();
    private bool _leftMouseWasDown;
    private (int Slot, string Name, DateTime AtUtc)? _pendingPress;
    private (int Slot, string Name, DateTime AtUtc)? _lastCardClick;
    private DateTime _lastRerollClickUtc = DateTime.MinValue;
    internal const int MinimumDisplayAugmentCards = 3;

    private int _quickCheckBusy;
    private int _postRenderReOcrBusy;
    private long _lastPostRenderReOcrTicks;
    private readonly HashSet<int> _augmentGapSyncedChampions = new();
    private readonly object _augmentGapLock = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? RequestResetPosition;
    public event Action<bool>? ClickThroughChanged;
    public event Action<double>? OpacityChanged;
    public event Action? RequestRebindHotkeys;
    public event Action<System.Drawing.Rectangle, IReadOnlyList<AugmentChoiceEvaluation>>? RequestShowAugmentOverlay;
    public event Action? RequestHideAugmentOverlay;
    public Func<OverlayDiagnosticContext>? DiagnosticContextProvider { get; set; }
    public Func<int>? DisplayedAugmentBadgeCountProvider { get; set; }

    public ObservableCollection<SkillBalanceDisplayItem> SkillBalanceEntries { get; } = new();
    public ObservableCollection<BuildItemDisplay> CoreBuildItems { get; } = new();
    public ObservableCollection<BuildItemDisplay> AlternativeItems { get; } = new();
    public ObservableCollection<BuildItemDisplay> TelemetryStartingItems { get; } = new();
    public ObservableCollection<ChampionListDisplayItem> FilteredChampions { get; } = new();
    public ObservableCollection<string> PickedAugments { get; } = new();

    private string _manualPickedAugmentQuery = string.Empty;
    public string ManualPickedAugmentQuery
    {
        get => _manualPickedAugmentQuery;
        set
        {
            if (SetField(ref _manualPickedAugmentQuery, value))
                OnPropertyChanged(nameof(ManualPickedAugmentSuggestions));
        }
    }

    public IEnumerable<string> ManualPickedAugmentSuggestions
    {
        get
        {
            string q = (_manualPickedAugmentQuery ?? string.Empty).Trim();
            if (q.Length == 0)
            {
                // When input is empty, surface current hero's recommended augments not yet picked
                if (_currentGuide is null) return Enumerable.Empty<string>();
                return _currentGuide.Augments
                    .SelectMany(g => g.Augments)
                    .Select(a => a.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n) && !PickedAugments.Contains(n, StringComparer.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(8);
            }

            return _catalog.AllKnownAugmentNames
                .Where(n => n.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                            !PickedAugments.Contains(n, StringComparer.OrdinalIgnoreCase))
                .Take(8);
        }
    }

    public bool HasPickedAugments => PickedAugments.Count > 0;
    public string PickedAugmentsStatusText => PickedAugments.Count == 0
        ? "暂无（局内左键选卡将自动记录，或点下方补录以触发海克斯组合提醒）"
        : $"已选 {PickedAugments.Count} 个 · 选卡时自动高亮高胜组合联动";

    public ArchmageRefreshTipView? ActiveArchmageRefreshTip =>
        ArchmageRefreshGuideService.ResolveActiveTip(_selectedChampionId, PickedAugments);
    public bool HasArchmageRefreshTip => ActiveArchmageRefreshTip is not null;
    public string ArchmageRefreshBadgeTitle => ActiveArchmageRefreshTip?.BadgeTitle ?? string.Empty;
    public string ArchmageRefreshThresholdText => ActiveArchmageRefreshTip?.ThresholdSummary ?? string.Empty;
    public string ArchmageRefreshAugmentText => ActiveArchmageRefreshTip?.AugmentSummary ?? string.Empty;
    public string ArchmageRefreshItemText => ActiveArchmageRefreshTip?.ItemSummary ?? string.Empty;
    public string ArchmageRefreshCompactText => ActiveArchmageRefreshTip?.CompactSummary ?? string.Empty;

    private void RefreshArchmageRefreshTipProperties()
    {
        OnPropertyChanged(nameof(ActiveArchmageRefreshTip));
        OnPropertyChanged(nameof(HasArchmageRefreshTip));
        OnPropertyChanged(nameof(ArchmageRefreshBadgeTitle));
        OnPropertyChanged(nameof(ArchmageRefreshThresholdText));
        OnPropertyChanged(nameof(ArchmageRefreshAugmentText));
        OnPropertyChanged(nameof(ArchmageRefreshItemText));
        OnPropertyChanged(nameof(ArchmageRefreshCompactText));
    }

    private string _championName = "亚索";
    public string ChampionName { get => _championName; set => SetField(ref _championName, value); }

    private string _championTitle = "疾风剑豪";
    public string ChampionTitle { get => _championTitle; set => SetField(ref _championTitle, value); }

    private string _championIconUrl = string.Empty;
    public string ChampionIconUrl { get => _championIconUrl; set => SetField(ref _championIconUrl, value); }

    private string _aramKitRank = "#1";
    public string AramKitRank { get => _aramKitRank; set => SetField(ref _aramKitRank, value); }

    private string _tierBadge = "S";
    public string TierBadge { get => _tierBadge; set => SetField(ref _tierBadge, value); }

    private string _winRateDisplay = "--";
    public string WinRateDisplay { get => _winRateDisplay; set => SetField(ref _winRateDisplay, value); }

    private string _damageBonus = "常规数值";
    public string DamageBonus { get => _damageBonus; set => SetField(ref _damageBonus, value); }

    private string _skillOrder = "--";
    public string SkillOrder { get => _skillOrder; set => SetField(ref _skillOrder, value); }

    private static System.Windows.Media.SolidColorBrush CreateFrozenStatusBrush(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly System.Windows.Media.Brush BrushStatusOffline = CreateFrozenStatusBrush(148, 163, 184);
    private static readonly System.Windows.Media.Brush BrushStatusClient = CreateFrozenStatusBrush(200, 170, 110);
    private static readonly System.Windows.Media.Brush BrushStatusChampSelect = CreateFrozenStatusBrush(10, 200, 185);
    private static readonly System.Windows.Media.Brush BrushStatusInGame = CreateFrozenStatusBrush(52, 211, 153);

    private string _connectionStatusText = "未检测到客户端（支持手动检索）";
    public string ConnectionStatusText { get => _connectionStatusText; set => SetField(ref _connectionStatusText, value); }

    private System.Windows.Media.Brush _connectionStatusColor = BrushStatusOffline;
    public System.Windows.Media.Brush ConnectionStatusColor { get => _connectionStatusColor; set => SetField(ref _connectionStatusColor, value); }

    private int _consecutiveNonInGamePolls;

    private void UpdateConnectionStatus(string text, System.Windows.Media.Brush brush)
    {
        if (!string.Equals(_connectionStatusText, text, StringComparison.Ordinal))
            ConnectionStatusText = text;
        if (!ReferenceEquals(_connectionStatusColor, brush))
            ConnectionStatusColor = brush;
    }

    private bool _isClickThroughLocked;
    public bool IsClickThroughLocked
    {
        get => _isClickThroughLocked;
        set
        {
            if (SetField(ref _isClickThroughLocked, value))
            {
                _settings.InGameOverlayClickThrough = value;
                _catalog.SaveSettings(_settings);
                OnPropertyChanged(nameof(ClickThroughStatusHint));
                ClickThroughChanged?.Invoke(value);
            }
        }
    }

    private bool _isCompactMode;
    public bool IsCompactMode
    {
        get => _isCompactMode;
        set
        {
            if (SetField(ref _isCompactMode, value))
            {
                _settings.CompactMode = value;
                _catalog.SaveSettings(_settings);
            }
        }
    }

    private double _windowOpacity = 0.94;
    public double WindowOpacity
    {
        get => _windowOpacity;
        set
        {
            double clamped = Math.Clamp(value, 0.4, 1.0);
            if (SetField(ref _windowOpacity, clamped))
            {
                OnPropertyChanged(nameof(WindowOpacityDisplay));
                OpacityChanged?.Invoke(clamped);
                _settings.Opacity = clamped;
                _catalog.SaveSettings(_settings);
            }
        }
    }

    public string WindowOpacityDisplay => $"{Math.Round(WindowOpacity * 100)}%";

    private string _lolClientDirectory = @"D:\WeGameApps\英雄联盟\LeagueClient";
    public string LolClientDirectory
    {
        get => _lolClientDirectory;
        set
        {
            if (SetField(ref _lolClientDirectory, value))
            {
                _settings.LolInstallDir = value;
                _catalog.SaveSettings(_settings);
            }
        }
    }

    private string _championSearchText = string.Empty;
    public string ChampionSearchText
    {
        get => _championSearchText;
        set
        {
            if (SetField(ref _championSearchText, value))
                RebuildChampionList();
        }
    }

    private string _hotkeyToggle = "F9";
    public string HotkeyToggle
    {
        get => _hotkeyToggle;
        set
        {
            if (SetField(ref _hotkeyToggle, value))
                ValidateHotkeys();
        }
    }

    private string _hotkeyLock = "F10";
    public string HotkeyLock
    {
        get => _hotkeyLock;
        set
        {
            if (SetField(ref _hotkeyLock, value))
                ValidateHotkeys();
        }
    }

    private string _hotkeyCompact = "F8";
    public string HotkeyCompact
    {
        get => _hotkeyCompact;
        set
        {
            if (SetField(ref _hotkeyCompact, value))
                ValidateHotkeys();
        }
    }

    private string _hotkeyScanAugments = "F7";
    public string HotkeyScanAugments
    {
        get => _hotkeyScanAugments;
        set
        {
            if (SetField(ref _hotkeyScanAugments, value))
                ValidateHotkeys();
        }
    }

    private string _hotkeyWarningText = string.Empty;
    public string HotkeyWarningText
    {
        get => _hotkeyWarningText;
        set
        {
            if (SetField(ref _hotkeyWarningText, value))
                OnPropertyChanged(nameof(HasHotkeyWarning));
        }
    }

    public bool HasHotkeyWarning => !string.IsNullOrWhiteSpace(HotkeyWarningText);

    private bool _autoScanAugments = true;
    public bool AutoScanAugments
    {
        get => _autoScanAugments;
        set
        {
            if (SetField(ref _autoScanAugments, value))
            {
                _settings.AutoScanAugments = value;
                _catalog.SaveSettings(_settings);
                UpdateAugmentTimerState();
            }
        }
    }

    private bool _saveDebugCaptures = true;
    public bool SaveDebugCaptures
    {
        get => _saveDebugCaptures;
        set
        {
            if (SetField(ref _saveDebugCaptures, value))
            {
                _settings.SaveDebugCaptures = value;
                _catalog.SaveSettings(_settings);
            }
        }
    }

    private string _diagnosticLogText = string.Empty;
    public string DiagnosticLogText
    {
        get => _diagnosticLogText;
        private set => SetField(ref _diagnosticLogText, value);
    }

    private string _statusToast = string.Empty;
    public string StatusToast { get => _statusToast; set => SetField(ref _statusToast, value); }

    public ICommand SyncAramKitCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand ResetWindowPositionCommand { get; }
    public ICommand DetectMatchCommand { get; }
    public ICommand SelectChampionCommand { get; }
    public ICommand ApplyHotkeysCommand { get; }
    public ICommand ResetDefaultHotkeysCommand { get; }
    public ICommand RunDiagnosticScanCommand { get; }
    public ICommand OpenLogsFolderCommand { get; }
    public ICommand CopyLogsCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand AddPickedAugmentCommand { get; }
    public ICommand RemovePickedAugmentCommand { get; }
    public ICommand ClearPickedAugmentsCommand { get; }
    public ICommand RestartAsAdminCommand { get; }

    public MainViewModel() : this(new CatalogService()) { }

    public MainViewModel(CatalogService catalog)
    {
        _catalog = catalog;
        _settings = _catalog.LoadSettings();
        _windowOpacity = _settings.Opacity;
        _isCompactMode = _settings.CompactMode;
        _isClickThroughLocked = _settings.InGameOverlayClickThrough;
        _isInGameOverlayVisible = false;
        _lolClientDirectory = _settings.LolInstallDir;
        _hotkeyToggle = _settings.HotkeyToggle;
        _hotkeyLock = _settings.HotkeyLock;
        _hotkeyCompact = _settings.HotkeyCompact;
        _hotkeyScanAugments = _settings.HotkeyScanAugments;
        _autoScanAugments = _settings.AutoScanAugments;
        _saveDebugCaptures = _settings.SaveDebugCaptures;

        _augmentScanTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _augmentScanTimer.Tick += OnAugmentScanTick;

        _clickWatchTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(45)
        };
        _clickWatchTimer.Tick += OnClickWatchTick;

        PickedAugments.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasPickedAugments));
            OnPropertyChanged(nameof(PickedAugmentsStatusText));
            OnPropertyChanged(nameof(ManualPickedAugmentSuggestions));
            RefreshArchmageRefreshTipProperties();
        };

        SyncAramKitCommand = new AsyncRelayCommand(_ => SyncCurrentChampionAsync());
        OpenSettingsCommand = new RelayCommand(_ =>
        {
            ActiveNavIndex = 3;
            RefreshDiagnosticLogText();
        });
        ResetWindowPositionCommand = new RelayCommand(_ => RequestResetPosition?.Invoke());
        DetectMatchCommand = new AsyncRelayCommand(_ => ProbeMatchOnceAsync());
        SelectChampionCommand = new RelayCommand(p =>
        {
            if (p is ChampionListDisplayItem item)
            {
                ActiveNavIndex = 0;
                _ = SelectChampionAsync(item.Id);
            }
        });
        ApplyHotkeysCommand = new RelayCommand(_ => ApplyHotkeys());
        ResetDefaultHotkeysCommand = new RelayCommand(_ => ResetDefaultHotkeys());
        RunDiagnosticScanCommand = new AsyncRelayCommand(_ => ToggleOrScanAugmentOverlayAsync(forceVerboseDiag: true));
        OpenLogsFolderCommand = new RelayCommand(_ => OpenLogsFolder());
        CopyLogsCommand = new RelayCommand(_ => CopyLogsToClipboard());
        ClearLogsCommand = new RelayCommand(_ =>
        {
            DiagnosticLogger.ClearLogs();
            RefreshDiagnosticLogText();
            StatusToast = "已清空诊断日志";
        });
        AddPickedAugmentCommand = new RelayCommand(p => RecordPickedAugment(p as string));
        RemovePickedAugmentCommand = new RelayCommand(p =>
        {
            if (p is string name)
            {
                string? existing = PickedAugments.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
                if (existing is not null) PickedAugments.Remove(existing);
            }
        });
        ClearPickedAugmentsCommand = new RelayCommand(_ => PickedAugments.Clear());
        RestartAsAdminCommand = new RelayCommand(_ => TryRestartAsAdministrator());

        DiagnosticLogger.LogUpdated += OnDiagnosticLogUpdated;
        RefreshDiagnosticLogText();

        LoadCachedTierList();
        RebuildChampionList();
        InitializeLeaderboardsCommands();
        InitializeBuildsAndNavCommands();
        _ = InitializeAsync();
    }

    public ClientSettings CurrentSettings => _settings;

    public void SaveWindowBounds(double left, double top, double width, double height)
    {
        _settings.WindowLeft = left;
        _settings.WindowTop = top;
        _settings.WindowWidth = width;
        _settings.WindowHeight = height;
        _catalog.SaveSettings(_settings);
    }

    public void SaveInGameOverlayBounds(double left, double top, double width, double height)
    {
        _settings.InGameOverlayLeft = left;
        _settings.InGameOverlayTop = top;
        _settings.InGameOverlayWidth = width;
        _settings.InGameOverlayHeight = height;
        _catalog.SaveSettings(_settings);
    }

    public void SetHotkeyRegistrationWarnings(IReadOnlyList<string> warnings)
    {
        if (warnings.Count > 0)
            HotkeyWarningText = string.Join("；", warnings);
        else if (!ValidateHotkeys())
            HotkeyWarningText = string.Empty;
    }

    private bool ValidateHotkeys()
    {
        var specs = new[]
        {
            ("显示/隐藏", HotkeyToggle),
            ("穿透锁定", HotkeyLock),
            ("精简模式", HotkeyCompact),
            ("海克斯识别", HotkeyScanAugments)
        };

        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (label, spec) in specs)
        {
            if (string.IsNullOrWhiteSpace(spec)) continue;
            string trimmed = spec.Trim();
            if (!GlobalHotkeyManager.TryParseHotkey(trimmed, out _, out _, out string? parseErr))
            {
                HotkeyWarningText = $"{label}按键格式无效：{parseErr}";
                return true;
            }
            if (seen.TryGetValue(trimmed, out string? prevLabel))
            {
                HotkeyWarningText = $"按键冲突：{trimmed} 同时绑定了「{prevLabel}」与「{label}」";
                return true;
            }
            seen[trimmed] = label;
        }

        HotkeyWarningText = string.Empty;
        return false;
    }

    private void ApplyHotkeys()
    {
        if (ValidateHotkeys()) return;

        _settings.HotkeyToggle = HotkeyToggle.Trim();
        _settings.HotkeyLock = HotkeyLock.Trim();
        _settings.HotkeyCompact = HotkeyCompact.Trim();
        _settings.HotkeyScanAugments = HotkeyScanAugments.Trim();
        _catalog.SaveSettings(_settings);

        RequestRebindHotkeys?.Invoke();
        if (!HasHotkeyWarning)
            StatusToast = "自定义按键已保存并生效";
    }

    private void ResetDefaultHotkeys()
    {
        HotkeyToggle = "F9";
        HotkeyLock = "F10";
        HotkeyCompact = "F8";
        HotkeyScanAugments = "F7";
        ApplyHotkeys();
    }

    private void UpdateAugmentTimerState()
    {
        bool ocrKnownUnavailable = _ocrService.IsOcrInitialized && !_ocrService.IsOcrAvailable;
        if ((_isInGame || _hasGameWindow) && _autoScanAugments && !ocrKnownUnavailable)
        {
            _ocrService.WarmupInBackground();
            _ocrService.ResetCachedBounds();
            if (!_augmentScanTimer.IsEnabled)
            {
                _augmentScanTimer.Start();
                // Fire first scan immediately instead of waiting a full timer interval
                if (!_isAugmentOverlayVisible && _ocrCts is null)
                    _ = RunFullAugmentScanAsync();
            }
        }
        else
        {
            _augmentScanTimer.Stop();
            _ocrCts?.Cancel();
            HideAugmentOverlayInternal();
        }
    }

    private (int ChampKey, string HeroName, double? BaseWinRatePct, IReadOnlyDictionary<string, HeroAugmentStatEntry>? HeroAugments, Func<string, MatchedAugmentCombo?> ComboResolver, Func<string, string?> SummaryResolver)
        ResolveActiveChampionTelemetry()
    {
        ChampionCatalogEntry? entry = _catalog.FindByIdentifier(_selectedChampionId);
        int champKey = entry?.Key ?? 0;
        string heroName = !string.IsNullOrWhiteSpace(ChampionName)
            ? ChampionName
            : (entry?.Name ?? _selectedChampionId);

        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugs = champKey > 0
            ? _catalog.GetHeroAugmentStats(champKey)
            : null;
        HeroStatMetaEntry? heroMeta = champKey > 0 ? _catalog.GetHeroStatMeta(champKey) : null;

        double? baseWr = heroMeta is { WinRate: > 0 }
            ? heroMeta.WinRate
            : (_currentGuide is not null ? AugmentMatcher.ParsePercent(_currentGuide.Header.WinRate) is > 0 and var gw ? gw : null : null);

        string[] ownedSnapshot = PickedAugments.ToArray();
        Func<string, MatchedAugmentCombo?> comboResolver = cand =>
            _catalog.FindBestComboWithOwned(champKey, cand, ownedSnapshot);
        Func<string, string?> summaryResolver = cand => _catalog.GetAugmentSummary(cand);

        return (champKey, heroName, baseWr, heroAugs, comboResolver, summaryResolver);
    }

    internal void RecordPickedAugment(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        string trimmed = name.Trim();
        if (PickedAugments.Any(x => string.Equals(AugmentMatcher.Normalize(x), AugmentMatcher.Normalize(trimmed), StringComparison.Ordinal)))
            return;

        PickedAugments.Add(trimmed);
        ManualPickedAugmentQuery = string.Empty;
        DiagnosticLogger.Info("PICK", $"Recorded picked augment '{trimmed}' (total={PickedAugments.Count})");
    }

    internal void ResetPickedAugmentsIfMatchChanged(bool isInGame, string? heroKeyOrId, double gameTimeSeconds)
    {
        bool leftGame = _wasInGameForReset && !isInGame;
        bool timeRewound = isInGame && _lastLiveGameTime >= 0 && gameTimeSeconds >= 0 && gameTimeSeconds < _lastLiveGameTime - 25.0;
        bool heroChanged = !string.IsNullOrWhiteSpace(heroKeyOrId) &&
                           !string.IsNullOrWhiteSpace(_lastDetectedChampionId) &&
                           !string.Equals(_lastDetectedChampionId, heroKeyOrId, StringComparison.OrdinalIgnoreCase);

        if (leftGame || timeRewound || heroChanged)
        {
            if (PickedAugments.Count > 0)
            {
                PickedAugments.Clear();
                DiagnosticLogger.Info("PICK", $"Cleared picked augments (leftGame={leftGame}, timeRewound={timeRewound}, heroChanged={heroChanged})");
            }
            _lastCardClick = null;
            _pendingPress = null;
        }

        _wasInGameForReset = isInGame;
        if (isInGame && gameTimeSeconds >= 0)
            _lastLiveGameTime = gameTimeSeconds;
        else if (!isInGame)
            _lastLiveGameTime = -1;
    }

    private void SetAugmentOverlayVisibleState(bool visible)
    {
        if (_isAugmentOverlayVisible == visible) return;
        _isAugmentOverlayVisible = visible;
        _augmentScanTimer.Interval = TimeSpan.FromMilliseconds(visible ? 120 : 250);

        if (visible)
        {
            _leftMouseWasDown = AugmentScreenOcrService.Win32MouseState.IsLeftButtonDown();
            if (!_clickWatchTimer.IsEnabled) _clickWatchTimer.Start();
        }
        else
        {
            _clickWatchTimer.Stop();
            _leftMouseWasDown = false;
            _pendingPress = null;
            _lastRenderedCardNames = Array.Empty<string?>();
            _lastRenderedCenterXRatios = Array.Empty<double?>();
        }
    }

    private void OnClickWatchTick(object? sender, EventArgs e)
    {
        if (!_isAugmentOverlayVisible) return;
        System.Drawing.Rectangle canvas = _lastDetectedCanvasBounds;
        if (canvas.Width <= 0 || canvas.Height <= 0) return;

        if (AugmentScreenOcrService.Win32MouseState.TryReadLeftClickEdge(ref _leftMouseWasDown, out int cx, out int cy))
        {
            int activeSlotCount = _lastRenderedCardNames.Count >= 4 ? 4 : 3;
            int? slot = AugmentScreenOcrService.TryHitTestAugmentCardSlot(
                canvas, cx, cy, activeSlotCount, _lastRenderedCenterXRatios);
            if (slot is int s && s >= 0 && s < _lastRenderedCardNames.Count && !string.IsNullOrWhiteSpace(_lastRenderedCardNames[s]))
            {
                string pickedName = _lastRenderedCardNames[s]!;
                DateTime now = DateTime.UtcNow;
                _pendingPress = (s, pickedName, now);
                _lastCardClick = (s, pickedName, now);
                _lastRerollClickUtc = DateTime.MinValue;
            }
            else if (AugmentScreenOcrService.IsInRerollDiceZone(canvas, cx, cy))
            {
                _lastRerollClickUtc = DateTime.UtcNow;
            }
            return;
        }

        if (_pendingPress is { } pending)
        {
            bool stillDown = AugmentScreenOcrService.Win32MouseState.IsLeftButtonDown();
            double elapsedMs = (DateTime.UtcNow - pending.AtUtc).TotalMilliseconds;
            if (!stillDown || elapsedMs >= 70.0)
            {
                _pendingPress = null;
                _ = RunQuickOverlayCheckAsync(fromClick: true);
            }
        }
    }

    private async void OnAugmentScanTick(object? sender, EventArgs e)
    {
        if ((!_isInGame && !_hasGameWindow) || !_autoScanAugments) return;

        if (_isAugmentOverlayVisible)
        {
            await RunQuickOverlayCheckAsync(fromClick: false);
            return;
        }

        if (_ocrCts is not null) return;
        await RunFullAugmentScanAsync();
    }

    private async Task RunQuickOverlayCheckAsync(bool fromClick)
    {
        if (!_isAugmentOverlayVisible) return;
        if (Interlocked.CompareExchange(ref _quickCheckBusy, 1, 0) != 0) return;

        try
        {
            var (_, _, _, heroAugs, _, _) = ResolveActiveChampionTelemetry();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            QuickCardCheckResult quick = await _ocrService.QuickVerifyAugmentScreenStillOpenAsync(
                _currentGuide,
                _catalog.AugmentsByName,
                heroAugs,
                _lastRenderedCardNames,
                allowScreenFallback: _isInGame,
                cts.Token);

            if (!quick.IsOpen)
            {
                // Picked card click -> immediate zero-linger dismissal
                if (fromClick || (_lastCardClick is { } activeClk && (DateTime.UtcNow - activeClk.AtUtc).TotalMilliseconds <= 750.0))
                {
                    HideAugmentOverlayInternal();
                    if (_lastCardClick is { } clk && (DateTime.UtcNow - clk.AtUtc).TotalMilliseconds <= 750.0)
                    {
                        RecordPickedAugment(clk.Name);
                        _lastCardClick = null;
                    }
                    return;
                }

                // Recent dice reroll click -> keep overlay steady through card-flip animation and update in place
                if ((DateTime.UtcNow - _lastRerollClickUtc).TotalMilliseconds <= 650.0)
                {
                    await Task.Delay(110);
                    if (_isAugmentOverlayVisible)
                    {
                        _lastRerollClickUtc = DateTime.MinValue;
                        await RunFullAugmentScanAsync();
                    }
                    return;
                }

                // No recent card click or dice click -> quick 80ms confirm to prevent transient animation blink
                await Task.Delay(80);
                if (!_isAugmentOverlayVisible) return;

                QuickCardCheckResult confirm = await _ocrService.QuickVerifyAugmentScreenStillOpenAsync(
                    _currentGuide,
                    _catalog.AugmentsByName,
                    heroAugs,
                    _lastRenderedCardNames,
                    allowScreenFallback: _isInGame,
                    CancellationToken.None);

                if (!confirm.IsOpen)
                {
                    HideAugmentOverlayInternal();
                }
                else if (confirm.AnyCardChanged)
                {
                    _lastCardClick = null;
                    await RunFullAugmentScanAsync();
                }
                return;
            }

            if (quick.AnyCardChanged)
            {
                _lastCardClick = null;
                await RunFullAugmentScanAsync();
            }
            else if (fromClick)
            {
                // Brief click-to-close fade animation fallback: check once more after 75ms
                await Task.Delay(75);
                if (_isAugmentOverlayVisible)
                {
                    QuickCardCheckResult retry = await _ocrService.QuickVerifyAugmentScreenStillOpenAsync(
                        _currentGuide,
                        _catalog.AugmentsByName,
                        heroAugs,
                        _lastRenderedCardNames,
                        allowScreenFallback: _isInGame,
                        CancellationToken.None);

                    if (!retry.IsOpen)
                    {
                        HideAugmentOverlayInternal();
                        if (_lastCardClick is { } clk && (DateTime.UtcNow - clk.AtUtc).TotalMilliseconds <= 750.0)
                        {
                            RecordPickedAugment(clk.Name);
                            _lastCardClick = null;
                        }
                    }
                    else if (retry.AnyCardChanged)
                    {
                        _lastCardClick = null;
                        await RunFullAugmentScanAsync();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DiagnosticLogger.Error("SCAN", "RunQuickOverlayCheckAsync failed", ex); }
        finally
        {
            Interlocked.Exchange(ref _quickCheckBusy, 0);
        }
    }

    internal static AugmentScreenOcrResult SelectPreferredScanResult(
        AugmentScreenOcrResult initial,
        AugmentScreenOcrResult retry)
    {
        if (!retry.IsAugmentScreenDetected) return initial;
        if (!initial.IsAugmentScreenDetected) return retry;
        return retry.MatchedCardCount >= initial.MatchedCardCount ? retry : initial;
    }

    internal static bool ShouldDisplayScanResult(AugmentScreenOcrResult scan, bool isManualTrigger)
    {
        if (!scan.IsAugmentScreenDetected || scan.MatchedCardCount <= 0)
            return false;

        if (scan.MatchedCardCount >= MinimumDisplayAugmentCards)
            return true;

        return isManualTrigger && scan.MatchedCardCount >= 2;
    }

    /// <summary>
    /// Cross-frame stability confirmation for 2-of-3 / 2-of-4 detections:
    /// prevents waiting 30-50s when a single card has extreme glow/new text, while still
    /// strictly rejecting transient 1-frame gameplay false positives (where retry drops to 0).
    /// </summary>
    internal static bool ShouldDisplayConfirmedPartialResult(
        AugmentScreenOcrResult initial,
        AugmentScreenOcrResult retry)
    {
        if (!initial.IsAugmentScreenDetected || !retry.IsAugmentScreenDetected)
            return false;
        if (initial.MatchedCardCount < 2 || retry.MatchedCardCount < 2)
            return false;

        var initNames = new HashSet<string>(
            initial.Cards.Where(c => !string.IsNullOrWhiteSpace(c.MatchedName))
                         .Select(c => AugmentMatcher.Normalize(c.MatchedName)),
            StringComparer.Ordinal);
        int stableCount = retry.Cards
            .Where(c => !string.IsNullOrWhiteSpace(c.MatchedName))
            .Select(c => AugmentMatcher.Normalize(c.MatchedName))
            .Distinct(StringComparer.Ordinal)
            .Count(n => initNames.Contains(n));
        return stableCount >= 2;
    }

    private async Task<(AugmentScreenOcrResult Scan, bool ForcedReOcrRan, bool ConfirmedPartial)> CaptureAndEnsureMinimumCardsAsync(
        bool bypassBorderFilter,
        bool allowScreenFallback,
        OverlayDiagnosticContext? diagCtx,
        bool isManualTrigger,
        CancellationToken ct)
    {
        var (_, heroName, baseWr, heroAugs, comboResolver, summaryResolver) = ResolveActiveChampionTelemetry();
        AugmentScreenOcrResult scan = await _ocrService.CaptureAndEvaluateAsync(
            _currentGuide,
            _catalog.AugmentsByName,
            bypassBorderFilter: bypassBorderFilter,
            allowScreenFallback: allowScreenFallback,
            ct: ct,
            diagCtx: diagCtx,
            heroName: heroName,
            heroBaseWinRatePct: baseWr,
            heroAugmentStats: heroAugs,
            comboResolver: comboResolver,
            summaryResolver: summaryResolver,
            forceFullProbe: isManualTrigger);

        if (!scan.IsAugmentScreenDetected || scan.MatchedCardCount >= MinimumDisplayAugmentCards)
            return (scan, false, false);

        DiagnosticLogger.Warn("OCR",
            $"Display guard detected {scan.MatchedCardCount} (<{MinimumDisplayAugmentCards}) cards in {scan.SlotCount}-slot layout; forcing fresh re-OCR pass of current page...");
        if (isManualTrigger)
            StatusToast = $"检测到仅 {scan.MatchedCardCount} 张（少于3张），正在强制重新识别当前页面...";

        await Task.Delay(60, ct);
        // Only enable verbose window-enum + PNG dumps on explicit manual diagnostics; auto-retry stays fast!
        OverlayDiagnosticContext retryCtx = diagCtx is null
            ? new OverlayDiagnosticContext(null, false, IsClickThroughLocked, SaveDebugCaptures && isManualTrigger, ForceVerboseLog: isManualTrigger)
            : diagCtx with { ForceVerboseLog = isManualTrigger || diagCtx.ForceVerboseLog, SaveDebugCapture = isManualTrigger && diagCtx.SaveDebugCapture };

        AugmentScreenOcrResult retry = await _ocrService.CaptureAndEvaluateAsync(
            _currentGuide,
            _catalog.AugmentsByName,
            bypassBorderFilter: true,
            allowScreenFallback: allowScreenFallback || isManualTrigger,
            ct: ct,
            diagCtx: retryCtx,
            heroName: heroName,
            heroBaseWinRatePct: baseWr,
            heroAugmentStats: heroAugs,
            comboResolver: comboResolver,
            summaryResolver: summaryResolver,
            forceFullProbe: isManualTrigger);

        AugmentScreenOcrResult chosen = SelectPreferredScanResult(scan, retry);
        bool confirmedPartial = ShouldDisplayConfirmedPartialResult(scan, retry);
        DiagnosticLogger.Info("OCR",
            $"Forced re-OCR complete: initial={scan.MatchedCardCount}(slots={scan.SlotCount}) retry={retry.MatchedCardCount}(slots={retry.SlotCount}) chosen={chosen.MatchedCardCount}(slots={chosen.SlotCount}) confirmedPartial={confirmedPartial}");
        return (chosen, true, confirmedPartial);
    }

    private async Task RunFullAugmentScanAsync()
    {
        if (_ocrCts is not null) return;
        _ocrCts = new CancellationTokenSource();
        try
        {
            OverlayDiagnosticContext? diagCtx = DiagnosticContextProvider?.Invoke();
            var (scan, forcedReOcrRan, confirmedPartial) = await CaptureAndEnsureMinimumCardsAsync(
                bypassBorderFilter: false,
                allowScreenFallback: _isInGame,
                diagCtx: diagCtx,
                isManualTrigger: false,
                ct: _ocrCts.Token);

            if (ShouldDisplayScanResult(scan, isManualTrigger: false) || confirmedPartial)
            {
                ApplyDetectedOverlay(scan, allowPostRenderRetry: !forcedReOcrRan || confirmedPartial);
            }
            else if (_isAugmentOverlayVisible)
            {
                HideAugmentOverlayInternal();
            }
            else if (_ocrService.IsOcrInitialized && !_ocrService.IsOcrAvailable)
            {
                UpdateAugmentTimerState();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DiagnosticLogger.Error("SCAN", "RunFullAugmentScanAsync failed", ex); }
        finally
        {
            _ocrCts?.Dispose();
            _ocrCts = null;
        }
    }

    private void ApplyDetectedOverlay(AugmentScreenOcrResult scan, bool allowPostRenderRetry = true)
    {
        _lastDetectedCanvasBounds = scan.GameBoundsPx;
        _lastRenderedCardNames = scan.Cards.Select(c => c.MatchedName).ToArray();
        _lastRenderedCenterXRatios = scan.Cards.Select(c => c.CardCenterXRatio).ToArray();
        SetAugmentOverlayVisibleState(true);
        RequestShowAugmentOverlay?.Invoke(scan.GameBoundsPx, scan.Cards);

        int? renderedCount = DisplayedAugmentBadgeCountProvider?.Invoke();
        if (allowPostRenderRetry && renderedCount is < MinimumDisplayAugmentCards)
        {
            TriggerPostRenderIncompleteRescan();
        }
    }

    private void TriggerPostRenderIncompleteRescan()
    {
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastPostRenderReOcrTicks);
        if (now - prev < 800) return;
        if (Interlocked.CompareExchange(ref _postRenderReOcrBusy, 1, 0) != 0) return;
        Interlocked.Exchange(ref _lastPostRenderReOcrTicks, now);

        Dispatcher? disp = System.Windows.Application.Current?.Dispatcher ?? _augmentScanTimer.Dispatcher;
        if (disp is null || disp.HasShutdownStarted)
        {
            Interlocked.Exchange(ref _postRenderReOcrBusy, 0);
            return;
        }

        disp.InvokeAsync(async () =>
        {
            try
            {
                await Task.Delay(350);
                if (!_isAugmentOverlayVisible) return;

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                OverlayDiagnosticContext? baseCtx = DiagnosticContextProvider?.Invoke();
                OverlayDiagnosticContext retryCtx = baseCtx is null
                    ? new OverlayDiagnosticContext(null, false, IsClickThroughLocked, false, ForceVerboseLog: false)
                    : baseCtx with { ForceVerboseLog = false, SaveDebugCapture = false };

                var (_, heroName, baseWr, heroAugs, comboResolver, summaryResolver) = ResolveActiveChampionTelemetry();
                AugmentScreenOcrResult retry = await _ocrService.CaptureAndEvaluateAsync(
                    _currentGuide,
                    _catalog.AugmentsByName,
                    bypassBorderFilter: true,
                    allowScreenFallback: _isInGame || _hasGameWindow,
                    ct: cts.Token,
                    diagCtx: retryCtx,
                    heroName: heroName,
                    heroBaseWinRatePct: baseWr,
                    heroAugmentStats: heroAugs,
                    comboResolver: comboResolver,
                    summaryResolver: summaryResolver,
                    forceFullProbe: false);

                if (ShouldDisplayScanResult(retry, isManualTrigger: false))
                {
                    ApplyDetectedOverlay(retry, allowPostRenderRetry: false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagnosticLogger.Error("OCR", "Post-render re-OCR failed", ex); }
            finally
            {
                Interlocked.Exchange(ref _postRenderReOcrBusy, 0);
            }
        });
    }

    public async Task ToggleOrScanAugmentOverlayAsync(bool forceVerboseDiag = false)
    {
        if (_isAugmentOverlayVisible && !forceVerboseDiag)
        {
            HideAugmentOverlayInternal();
            StatusToast = "已隐藏海克斯浮标";
            return;
        }

        StatusToast = forceVerboseDiag ? "正在执行诊断抓拍与识别..." : "正在识别局内海克斯选项...";
        OverlayDiagnosticContext? baseCtx = DiagnosticContextProvider?.Invoke();
        OverlayDiagnosticContext diagCtx = baseCtx is null
            ? new OverlayDiagnosticContext(null, false, IsClickThroughLocked, SaveDebugCaptures, true)
            : baseCtx with { ForceVerboseLog = true, SaveDebugCapture = SaveDebugCaptures || forceVerboseDiag };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var (scan, forcedReOcrRan, _) = await CaptureAndEnsureMinimumCardsAsync(
            bypassBorderFilter: true,
            allowScreenFallback: true,
            diagCtx: diagCtx,
            isManualTrigger: true,
            ct: cts.Token);

        if (!string.IsNullOrEmpty(scan.Error))
        {
            StatusToast = scan.Error;
            return;
        }

        if (ShouldDisplayScanResult(scan, isManualTrigger: true))
        {
            ApplyDetectedOverlay(scan, allowPostRenderRetry: !forcedReOcrRan);
            int matchedCount = scan.MatchedCardCount;
            int comboCount = scan.Cards.Count(c => c.ActiveCombo is not null);
            string src = string.IsNullOrWhiteSpace(scan.CanvasSourceDescription) ? string.Empty : $" · {scan.CanvasSourceDescription}";
            string cap = string.IsNullOrWhiteSpace(scan.CaptureMethod) ? string.Empty : $" [{scan.CaptureMethod}]";
            string comboTag = comboCount > 0 ? $"（含 {comboCount} 组组合联动!）" : string.Empty;
            string lowWarn = matchedCount < MinimumDisplayAugmentCards
                ? "（已强制二次OCR，不足3张）"
                : string.Empty;
            StatusToast = $"已识别 {matchedCount} 张海克斯卡牌{lowWarn}{comboTag}{src}{cap}";
        }
        else
        {
            HideAugmentOverlayInternal();
            string src = string.IsNullOrWhiteSpace(scan.CanvasSourceDescription) ? "当前屏幕" : scan.CanvasSourceDescription;
            string cap = string.IsNullOrWhiteSpace(scan.CaptureMethod) ? string.Empty : $" {scan.CaptureMethod}";
            string overlap = string.IsNullOrWhiteSpace(scan.MainWindowOverlapNote) ? string.Empty : $" | {scan.MainWindowOverlapNote}";
            string hint = string.IsNullOrWhiteSpace(scan.RawOcrSample) ? "未扫到有效文字" : $"OCR参考: {scan.RawOcrSample}";
            StatusToast = $"已扫描 {src}({cap})，未识别到海克斯{overlap}（{hint}）";
        }
        RefreshDiagnosticLogText();
    }

    private void HideAugmentOverlayInternal()
    {
        SetAugmentOverlayVisibleState(false);
        RequestHideAugmentOverlay?.Invoke();
    }

    private void LoadCachedTierList()
    {
        TierListCachePayload? cached = _catalog.LoadTierListCache();
        if (cached?.Entries is null) return;
        foreach (AramkitTierListEntry e in cached.Entries)
            _tierListMap[e.Slug] = e;
    }

    private async Task InitializeAsync()
    {
        _catalog.WarmupHeavyDataInBackground();
        await SelectChampionAsync(_selectedChampionId);
        StartupAutoSyncAsync();
        StartPollingLoop();
        // Pre-warm Windows WinRT OCR model in background after UI is interactive so in-game first scan is instant
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200).ConfigureAwait(false);
            _ocrService.WarmupInBackground();
        });
    }

    public void StartupAutoSyncAsync()
    {
        if (Interlocked.Exchange(ref _startupSyncStarted, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshHomeTierListQuietAsync().ConfigureAwait(false);
                await RefreshLeaderboardsAsync(CancellationToken.None).ConfigureAwait(false);
                await EnsureFreshGuideAsync(_selectedChampionId, CancellationToken.None).ConfigureAwait(false);
                await SyncHeroAugmentBundleQuietAsync(CancellationToken.None).ConfigureAwait(false);
                await SyncGlobalAugmentRankingsQuietAsync(CancellationToken.None).ConfigureAwait(false);
                await SyncChampionAugmentGapsQuietAsync(_selectedChampionId, CancellationToken.None).ConfigureAwait(false);
                await SyncAugmentCombosQuietAsync(CancellationToken.None).ConfigureAwait(false);
                if (System.Windows.Application.Current?.Dispatcher is { } disp)
                {
                    await disp.InvokeAsync(() =>
                    {
                        if (string.IsNullOrWhiteSpace(StatusToast) || StatusToast.Contains("正在"))
                            StatusToast = $"后台已自动同步 ARAMKit 组合与全英雄遥测（{DateTime.Now:HH:mm}）";
                    });
                }
            }
            catch { }
        });
    }

    private async Task SyncAugmentCombosQuietAsync(CancellationToken ct)
    {
        try
        {
            int activeKey = _catalog.FindByIdentifier(_selectedChampionId)?.Key ?? 0;
            IReadOnlyCollection<int>? keys = activeKey > 0 ? new[] { activeKey } : null;
            AugmentCombosBundle? fresh = await _aramkit.FetchLatestAugmentCombosAsync(
                _catalog.CurrentAugmentCombosBuildTimeMs,
                _catalog.CurrentAugmentCombosBundle,
                keys,
                ct).ConfigureAwait(false);
            if (fresh is not null)
            {
                _catalog.SaveAugmentCombosBundleCache(fresh);
                DiagnosticLogger.Info("SYNC",
                    $"Updated ARAMKit augment combos bundle version={fresh.Version} build={fresh.BuildTimeUnixMs} heroes={fresh.HeroCombos.Count}");
            }
        }
        catch { }
    }

    private async Task SyncHeroAugmentBundleQuietAsync(CancellationToken ct)
    {
        try
        {
            HeroAugmentBundle? fresh = await _aramkit
                .FetchLatestHeroAugmentBundleAsync(_catalog.CurrentHeroAugmentSeq, ct)
                .ConfigureAwait(false);
            if (fresh is not null)
            {
                _catalog.SaveHeroAugmentBundleCache(fresh);
                _catalog.ApplyHeroAugmentBundle(fresh);
                DiagnosticLogger.Info("SYNC",
                    $"Updated per-hero augment dataset to patch {fresh.Patch} seq {fresh.Seq} ({fresh.HeroAugments.Count} heroes)");
            }
        }
        catch { }
    }

    public async Task EnsureFreshGuideAsync(string championId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(championId)) return;
        if (!_catalog.IsGuideCacheStale(championId, GuideMaxAge)) return;

        try
        {
            AramkitHeroGuide fresh = await _aramkit.FetchHeroGuideAsync(championId, ct).ConfigureAwait(false);
            _catalog.SaveGuideToCache(fresh);

            if (string.Equals(_selectedChampionId, championId, StringComparison.OrdinalIgnoreCase))
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ApplyGuide(fresh));
            }
        }
        catch { }
    }

    private void StartPollingLoop()
    {
        _pollCts?.Cancel();
        _pollCts = new CancellationTokenSource();
        CancellationToken ct = _pollCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ProbeMatchOnceAsync(ct);
                    await Task.Delay(1200, ct);
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(2500, ct); }
            }
        }, ct);
    }

    private async Task ProbeMatchOnceAsync(CancellationToken ct = default)
    {
        GameProbeResult probe = await GameDetectorService.ProbeOnceAsync(LolClientDirectory, ct);
        bool hasGameWin = AugmentScreenOcrService.HasUsableLeagueGameWindow();

        await System.Windows.Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            bool wasInGame = _isInGame;
            bool wasGameWin = _hasGameWindow;
            bool wasScanActive = _isInGame || _hasGameWindow;
            bool pollIsInGame = probe.State == GameProbeState.InGame;
            if (pollIsInGame)
            {
                _consecutiveNonInGamePolls = 0;
                _isInGame = true;
            }
            else
            {
                _consecutiveNonInGamePolls++;
                // Require 2 consecutive non-InGame polls while game window is still alive to prevent transient live-client timeouts from flickering the overlay.
                if (!wasInGame || !hasGameWin || _consecutiveNonInGamePolls >= 2)
                    _isInGame = false;
            }
            _hasGameWindow = hasGameWin;
            if (probe.State is GameProbeState.ChampSelect or GameProbeState.InGame || hasGameWin)
                _ocrService.WarmupInBackground();

            if (wasInGame != _isInGame || wasGameWin != _hasGameWindow)
                DiagnosticLogger.Info("GAME", $"ProbeState={probe.State} isInGame={_isInGame} hasGameWindow={_hasGameWindow} ocrInit={_ocrService.IsOcrInitialized}");
            if (wasScanActive != (_isInGame || _hasGameWindow)) UpdateAugmentTimerState();
            if (!wasInGame && _isInGame && _settings.InGameOverlayVisible)
                SetOverlayVisibleFromMatchTransition(true);
            else if (wasInGame && !_isInGame)
                SetOverlayVisibleFromMatchTransition(false);

            if (probe.State != GameProbeState.None &&
                !string.IsNullOrWhiteSpace(probe.DetectedInstallDir) &&
                !string.Equals(LolClientDirectory, probe.DetectedInstallDir, StringComparison.OrdinalIgnoreCase))
            {
                LolClientDirectory = probe.DetectedInstallDir;
            }

            switch (probe.State)
            {
                case GameProbeState.InGame when probe.LiveGame is not null:
                    UpdateConnectionStatus($"对局中 · {probe.LiveGame.GameMode ?? "ARAM"}", BrushStatusInGame);

                    ChampionCatalogEntry? liveChamp =
                        _catalog.FindByIdentifier(probe.LiveGame.RawChampionId) ??
                        _catalog.FindByIdentifier(probe.LiveGame.LocalizedChampionName);

                    ResetPickedAugmentsIfMatchChanged(true, liveChamp?.Id, probe.LiveGame.GameTime);

                    if (liveChamp is not null &&
                        !string.Equals(liveChamp.Id, _lastDetectedChampionId, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastDetectedChampionId = liveChamp.Id;
                        await SelectChampionAsync(liveChamp.Id);
                    }
                    break;

                case GameProbeState.ChampSelect when probe.ChampSelect is not null:
                    ResetPickedAugmentsIfMatchChanged(false, null, -1);
                    UpdateConnectionStatus(
                        probe.ChampSelect.Value.IsLockedIn ? "选人已锁定 · 自动同步" : "选人预选中 · 自动同步",
                        BrushStatusChampSelect);

                    ChampionCatalogEntry? csChamp = _catalog.FindByKey(probe.ChampSelect.Value.ChampionKey);
                    if (csChamp is not null &&
                        !string.Equals(csChamp.Id, _lastDetectedChampionId, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastDetectedChampionId = csChamp.Id;
                        await SelectChampionAsync(csChamp.Id);
                    }
                    break;

                case GameProbeState.ClientRunning:
                    ResetPickedAugmentsIfMatchChanged(false, null, -1);
                    _lastDetectedChampionId = null;
                    UpdateConnectionStatus("客户端已连接（等待开局）", BrushStatusClient);
                    break;

                default:
                    ResetPickedAugmentsIfMatchChanged(false, null, -1);
                    _lastDetectedChampionId = null;
                    if (probe.IsLeagueProcessRunning)
                    {
                        UpdateConnectionStatus("检测到 LOL 进程但权限/目录受限（设置页可修复）", BrushStatusChampSelect);
                    }
                    else
                    {
                        UpdateConnectionStatus("未检测到客户端（支持手动检索）", BrushStatusOffline);
                    }
                    break;
            }
        });
    }

    public async Task SelectChampionAsync(string championId)
    {
        ChampionCatalogEntry? entry = _catalog.FindByIdentifier(championId);
        if (entry is not null)
        {
            _selectedChampionId = entry.Id;
            ChampionName = entry.Name;
            ChampionTitle = entry.Title;
            ChampionIconUrl = entry.Icon;
        }
        else
        {
            _selectedChampionId = championId;
            ChampionName = championId;
            ChampionTitle = string.Empty;
        }

        RefreshArchmageRefreshTipProperties();

        AramkitHeroGuide? cached = _catalog.GetCachedGuide(_selectedChampionId);
        if (cached is not null)
        {
            ApplyGuide(cached);
            _ = EnsureFreshGuideAsync(_selectedChampionId, CancellationToken.None);
            _ = Task.Run(() => SyncChampionAugmentGapsQuietAsync(_selectedChampionId, CancellationToken.None));
            return;
        }

        await SyncCurrentChampionAsync();
        _ = Task.Run(() => SyncChampionAugmentGapsQuietAsync(_selectedChampionId, CancellationToken.None));
    }

    private async Task SyncCurrentChampionAsync()
    {
        try
        {
            StatusToast = $"正在同步 {_selectedChampionId} ARAMKit 遥测...";
            AramkitHeroGuide fresh = await _aramkit.FetchHeroGuideAsync(_selectedChampionId, CancellationToken.None);
            _catalog.SaveGuideToCache(fresh);
            ApplyGuide(fresh);
            await SyncChampionAugmentGapsQuietAsync(_selectedChampionId, CancellationToken.None);
            StatusToast = $"已更新 {ChampionName} 最新 ARAMKit 遥测数据（{DateTime.Now:HH:mm}）";
        }
        catch (Exception ex)
        {
            StatusToast = $"同步失败：{ex.Message}";
        }
    }

    private async Task RefreshHomeTierListQuietAsync()
    {
        try
        {
            IReadOnlyList<AramkitTierListEntry> entries = await _aramkit.FetchHomeTierListAsync(CancellationToken.None);
            _catalog.SaveTierListCache(entries);
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                foreach (AramkitTierListEntry e in entries)
                    _tierListMap[e.Slug] = e;
                RebuildChampionList();
            });
        }
        catch { }
    }

    private async Task SyncGlobalAugmentRankingsQuietAsync(CancellationToken ct)
    {
        try
        {
            IReadOnlyList<AramkitGlobalAugmentStat> stats = await _aramkit.FetchGlobalAugmentRankingsAsync(ct).ConfigureAwait(false);
            if (stats.Count > 0)
            {
                _catalog.MergeGlobalAugmentRankings(stats);
                DiagnosticLogger.Info("SYNC", $"Merged {stats.Count} ARAMKit global augment rankings");
            }
        }
        catch { }
    }

    private async Task SyncChampionAugmentGapsQuietAsync(string championId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(championId)) return;
        int champKey = _catalog.FindByIdentifier(championId)?.Key
            ?? (int.TryParse(championId, out int parsed) ? parsed : 0);
        if (champKey <= 0) return;

        lock (_augmentGapLock)
        {
            if (!_augmentGapSyncedChampions.Add(champKey)) return;
        }

        try
        {
            IReadOnlyList<HeroAugmentStatEntry> entries = await _aramkit.FetchChampionAllAugmentsAsync(champKey, ct).ConfigureAwait(false);
            if (entries.Count > 0)
            {
                _catalog.MergeHeroAugmentGapStats(champKey, entries);
                DiagnosticLogger.Info("SYNC", $"Merged ARAMKit champion-details augments for hero {champKey} ({entries.Count} total)");
            }
        }
        catch
        {
            lock (_augmentGapLock) { _augmentGapSyncedChampions.Remove(champKey); }
        }
    }

    private void ApplyGuide(AramkitHeroGuide guide)
    {
        _currentGuide = guide;

        if (!string.IsNullOrWhiteSpace(guide.ChampionName)) ChampionName = guide.ChampionName;
        if (!string.IsNullOrWhiteSpace(guide.ChampionTitle)) ChampionTitle = guide.ChampionTitle;

        AramKitRank = guide.Header.Rank is int r ? $"#{r}" : "--";
        TierBadge = string.IsNullOrWhiteSpace(guide.Header.Tier) ? "-" : guide.Header.Tier;
        WinRateDisplay = string.IsNullOrWhiteSpace(guide.Header.WinRate) ? "--" : $"胜率 {guide.Header.WinRate}";

        if (guide.Header.BalanceModifiers.Count > 0)
            DamageBonus = string.Join(" · ", guide.Header.BalanceModifiers.Select(kv => $"{kv.Key} {kv.Value}"));
        else
            DamageBonus = "常规数值";

        SkillOrder = string.IsNullOrWhiteSpace(guide.Build.SkillOrder) ? "待同步" : guide.Build.SkillOrder;

        SkillBalanceEntries.Clear();
        foreach (AramkitBalanceEntry b in guide.Balance)
        {
            SkillBalanceEntries.Add(new SkillBalanceDisplayItem
            {
                SkillName = b.Ability,
                Description = b.Description
            });
        }

        OnPropertyChanged(nameof(HasSkillBalanceEntries));
        int champKey = _catalog.FindByIdentifier(_selectedChampionId)?.Key ?? 0;
        OnChampionSelectedForBuilds(_selectedChampionId, champKey, guide);
        OnPropertyChanged(nameof(ManualPickedAugmentSuggestions));
    }

    private void RebuildChampionList()
    {
        FilteredChampions.Clear();
        if (string.IsNullOrWhiteSpace(ChampionSearchText))
            return;

        foreach (ChampionCatalogEntry c in _catalog.Search(ChampionSearchText).Take(30))
        {
            _tierListMap.TryGetValue(c.Id.ToLowerInvariant(), out AramkitTierListEntry? tierInfo);
            AramkitHeroGuide? guide = _catalog.GetCachedGuide(c.Id);

            FilteredChampions.Add(new ChampionListDisplayItem
            {
                Id = c.Id,
                Key = c.Key,
                Name = c.Name,
                Title = c.Title,
                IconUrl = c.Icon,
                TierDisplay = tierInfo?.Tier ?? guide?.Header.Tier ?? "-",
                WinRateDisplay = tierInfo?.WinRate ?? guide?.Header.WinRate ?? "--",
                RankDisplay = tierInfo?.Rank is int r ? $"#{r}" : (guide?.Header.Rank is int gr ? $"#{gr}" : string.Empty)
            });
        }
    }

    private void OnDiagnosticLogUpdated()
    {
        Dispatcher? disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null || disp.HasShutdownStarted) return;
        if (disp.CheckAccess())
            RefreshDiagnosticLogText();
        else
            disp.BeginInvoke(DispatcherPriority.Background, RefreshDiagnosticLogText);
    }

    private void RefreshDiagnosticLogText()
    {
        DiagnosticLogText = DiagnosticLogger.GetRecentText(80);
    }

    private void OpenLogsFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(DiagnosticLogger.LogDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{DiagnosticLogger.LogDir}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusToast = $"无法打开日志目录：{ex.Message}";
        }
    }

    private void CopyLogsToClipboard()
    {
        try
        {
            string text = DiagnosticLogger.GetRecentText(150);
            if (string.IsNullOrWhiteSpace(text))
                text = $"日志路径: {DiagnosticLogger.LogFilePath}\n（当前尚无日志记录）";
            System.Windows.Clipboard.SetText(text);
            StatusToast = $"已复制最近诊断日志（路径：{DiagnosticLogger.LogDir}）";
        }
        catch (Exception ex)
        {
            StatusToast = $"复制失败：{ex.Message}";
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(prop);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    private void TryRestartAsAdministrator()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };
            System.Diagnostics.Process.Start(psi);
            System.Windows.Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            StatusToast = $"未完成管理员重启：{ex.Message}";
        }
    }

    public void Dispose()
    {
        DiagnosticLogger.LogUpdated -= OnDiagnosticLogUpdated;
        _clickWatchTimer.Stop();
        _augmentScanTimer.Stop();
        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        _pollCts?.Cancel();
        _pollCts?.Dispose();
    }
}
