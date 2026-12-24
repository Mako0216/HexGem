using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using HexGem.Services;
using HexGem.ViewModels;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace HexGem;

public partial class MainWindow : Window
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly MainViewModel _vm;
    private readonly InGameOverlayWindow _inGameOverlay;
    private readonly AugmentOverlayWindow _augmentOverlay;
    private readonly GlobalHotkeyManager _hotkeys;
    private readonly System.Windows.Controls.UserControl?[] _tabViews = new System.Windows.Controls.UserControl?[4];
    private WinForms.NotifyIcon? _trayIcon;
    private WinForms.ToolStripMenuItem? _trayToggleOverlayItem;
    private WinForms.ToolStripMenuItem? _trayToggleLockItem;
    private WinForms.ToolStripMenuItem? _trayToggleCompactItem;
    private WinForms.ToolStripMenuItem? _trayScanAugmentsItem;
    private bool _isClosing;
    private bool _explicitExitRequested;
    private bool _trayHintShown;

    public MainWindow() : this(new MainViewModel())
    {
    }

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        DataContext = _vm;
        _tabViews[0] = HeroGuideTabView;
        EnsureTabViewCreated(_vm.ActiveNavIndex);
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        Topmost = false;
        ShowInTaskbar = true;

        RestoreOrResetBounds();

        _hotkeys = new GlobalHotkeyManager(Dispatcher);
        _inGameOverlay = new InGameOverlayWindow(_vm);
        _augmentOverlay = new AugmentOverlayWindow();
        _vm.DiagnosticContextProvider = BuildDiagnosticContext;
        _vm.DisplayedAugmentBadgeCountProvider = () => _augmentOverlay.VisibleBadgeCount;

        WireViewModelEvents();
        InitializeTrayIcon();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnWindowLoaded;
        LocationChanged += (_, _) => PersistBoundsIfNormal();
        SizeChanged += (_, _) => PersistBoundsIfNormal();
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;

        DiagnosticLogger.Info("STARTUP",
            $"HexGem {AppInfo.VersionLabel} desktop client initialized. selfElev={DiagnosticLogger.IsCurrentProcessElevated()} logDir='{DiagnosticLogger.LogDir}'");
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveNavIndex))
            EnsureTabViewCreated(_vm.ActiveNavIndex);
    }

    private void EnsureTabViewCreated(int navIndex)
    {
        if (navIndex < 0 || navIndex >= _tabViews.Length || _tabViews[navIndex] is not null)
            return;

        System.Windows.Controls.UserControl? view = navIndex switch
        {
            1 => new Views.RankingsView(),
            2 => new Views.BoardsView(),
            3 => new Views.SettingsView(),
            _ => null
        };
        if (view is null) return;

        var visBinding = new System.Windows.Data.Binding(nameof(MainViewModel.ActiveNavIndex))
        {
            Converter = (System.Windows.Data.IValueConverter)FindResource("IntEqualsToVisibility"),
            ConverterParameter = navIndex
        };
        view.SetBinding(VisibilityProperty, visBinding);
        _tabViews[navIndex] = view;
        ViewsHost.Children.Add(view);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hotkeys.EnsureHookInstalled();
        RegisterAllHotkeys();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _inGameOverlay.ApplyClickThrough(_vm.IsClickThroughLocked);
        _inGameOverlay.ApplyOpacity(_vm.WindowOpacity);
        if (_vm.IsInGameOverlayVisible)
            _inGameOverlay.ShowOverlay();
        else
            _inGameOverlay.HideOverlay();
        RefreshTrayLabels();
    }

    private void RestoreOrResetBounds()
    {
        ClientSettings s = _vm.CurrentSettings;
        if (s.WindowWidth is >= 760 and <= 3840 && s.WindowHeight is >= 520 and <= 2160)
        {
            Width = s.WindowWidth.Value;
            Height = s.WindowHeight.Value;
            if (s.WindowLeft is double l && s.WindowTop is double t)
            {
                Rect area = SystemParameters.WorkArea;
                Left = Math.Clamp(l, area.Left, Math.Max(area.Left, area.Right - Width));
                Top = Math.Clamp(t, area.Top, Math.Max(area.Top, area.Bottom - Height));
                return;
            }
        }
        ResetWindowBoundsCentered();
    }

    private void ResetWindowBoundsCentered()
    {
        Rect wa = SystemParameters.WorkArea;
        Width = Math.Min(1120, Math.Max(900, wa.Width - 60));
        Height = Math.Min(740, Math.Max(600, wa.Height - 60));
        Left = wa.Left + (wa.Width - Width) / 2.0;
        Top = wa.Top + (wa.Height - Height) / 2.0;
        if (IsLoaded) _vm.SaveWindowBounds(Left, Top, Width, Height);
    }

    private void PersistBoundsIfNormal()
    {
        if (IsLoaded && WindowState == WindowState.Normal)
            _vm.SaveWindowBounds(Left, Top, Width, Height);
    }

    private void WireViewModelEvents()
    {
        _vm.RequestResetPosition += ResetWindowBoundsCentered;
        _vm.ClickThroughChanged += OnClickThroughChanged;
        _vm.OpacityChanged += op => Dispatcher.Invoke(() => _inGameOverlay.ApplyOpacity(op));
        _vm.RequestRebindHotkeys += () => Dispatcher.Invoke(RegisterAllHotkeys);
        _vm.RequestShowAugmentOverlay += OnRequestShowAugmentOverlay;
        _vm.RequestHideAugmentOverlay += OnRequestHideAugmentOverlay;
        _vm.InGameOverlayVisibilityChanged += OnInGameOverlayVisibilityChanged;
        _vm.RequestResetInGameOverlayPosition += OnRequestResetInGameOverlayPosition;
    }

    private void OnClickThroughChanged(bool locked)
    {
        Dispatcher.Invoke(() =>
        {
            DiagnosticLogger.Info("LOCK", $"InGameOverlay ClickThrough -> {locked}");
            _inGameOverlay.ApplyClickThrough(locked);
            RefreshTrayLabels();
        });
    }

    private void OnInGameOverlayVisibilityChanged(bool visible)
    {
        Dispatcher.Invoke(() =>
        {
            if (visible) _inGameOverlay.ShowOverlay();
            else _inGameOverlay.HideOverlay();
            RefreshTrayLabels();
        });
    }

    private void OnRequestResetInGameOverlayPosition()
    {
        Dispatcher.Invoke(() =>
        {
            _inGameOverlay.ResetPosition();
            if (!_vm.IsInGameOverlayVisible)
                _vm.IsInGameOverlayVisible = true;
            else
                _inGameOverlay.ShowOverlay();
        });
    }

    private string? _lastLoggedOverlaySignature;

    private void OnRequestShowAugmentOverlay(
        Drawing.Rectangle gameBoundsPx,
        IReadOnlyList<AugmentChoiceEvaluation> cards)
    {
        bool wasVisible = _augmentOverlay.IsVisible;
        _augmentOverlay.ShowAugments(gameBoundsPx, cards);

        int visibleCount = _augmentOverlay.VisibleBadgeCount;
        int slotCount = cards.Count >= 4 ? 4 : 3;
        string sig = string.Join(",", Array.ConvertAll(new List<AugmentChoiceEvaluation>(cards).ToArray(), c => c.MatchedName ?? string.Empty))
            + $"@{gameBoundsPx.Width}x{gameBoundsPx.Height}";
        if (!wasVisible || !string.Equals(sig, _lastLoggedOverlaySignature, StringComparison.Ordinal))
        {
            _lastLoggedOverlaySignature = sig;
            DiagnosticLogger.Info("OVERLAY",
                $"ShowAugmentOverlay visible={_augmentOverlay.IsVisible} rendered={visibleCount}/{slotCount} dip={_augmentOverlay.Width:F0}x{_augmentOverlay.Height:F0}@{_augmentOverlay.Left:F0},{_augmentOverlay.Top:F0} cards=[{sig}]");
        }

        if (visibleCount < MainViewModel.MinimumDisplayAugmentCards)
        {
            DiagnosticLogger.Warn("OVERLAY", $"ShowAugmentOverlay rendered {visibleCount} (<{MainViewModel.MinimumDisplayAugmentCards}) cards in {slotCount}-slot layout");
        }
    }

    private void OnRequestHideAugmentOverlay()
    {
        _lastLoggedOverlaySignature = null;
        _augmentOverlay.HideAugments();
    }

    private OverlayDiagnosticContext BuildDiagnosticContext() => new(
        _inGameOverlay.IsVisible ? Win32OverlayHelper.TryGetWindowScreenRect(_inGameOverlay) : null,
        _inGameOverlay.IsVisible,
        _vm.IsClickThroughLocked,
        _vm.SaveDebugCaptures,
        ForceVerboseLog: false);

    private void RegisterAllHotkeys()
    {
        _hotkeys.UnregisterAll();
        ClientSettings s = _vm.CurrentSettings;
        var warnings = new List<string>();

        if (!string.IsNullOrWhiteSpace(s.HotkeyToggle) &&
            !_hotkeys.Register(s.HotkeyToggle, () => _vm.IsInGameOverlayVisible = !_vm.IsInGameOverlayVisible, out string? w1) && w1 is not null)
            warnings.Add(w1);

        if (!string.IsNullOrWhiteSpace(s.HotkeyLock) &&
            !_hotkeys.Register(s.HotkeyLock, () => _vm.IsClickThroughLocked = !_vm.IsClickThroughLocked, out string? w2) && w2 is not null)
            warnings.Add(w2);

        if (!string.IsNullOrWhiteSpace(s.HotkeyCompact) &&
            !_hotkeys.Register(s.HotkeyCompact, () => _vm.IsCompactMode = !_vm.IsCompactMode, out string? w3) && w3 is not null)
            warnings.Add(w3);

        if (!string.IsNullOrWhiteSpace(s.HotkeyScanAugments) &&
            !_hotkeys.Register(s.HotkeyScanAugments, () => _ = _vm.ToggleOrScanAugmentOverlayAsync(), out string? w4) && w4 is not null)
            warnings.Add(w4);

        _vm.SetHotkeyRegistrationWarnings(warnings);
        RefreshTrayLabels();
    }

    private void InitializeTrayIcon()
    {
        Drawing.Icon trayNative = LoadEmbeddedAppIcon();
        using (Stream? iconStream = Assembly.GetExecutingAssembly()
                   .GetManifestResourceStream("HexGem.Resources.haidou.ico"))
        {
            if (iconStream is not null)
                Icon = BitmapFrame.Create(iconStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = trayNative,
            Text = AppInfo.WindowTitle,
            Visible = true
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("打开局外客户端主界面", null, (_, _) => Dispatcher.Invoke(RestoreAndActivateMainWindow));
        menu.Items.Add(new WinForms.ToolStripSeparator());

        _trayToggleOverlayItem = new WinForms.ToolStripMenuItem("显示/隐藏局内出装窗", null, (_, _) =>
            Dispatcher.Invoke(() => _vm.IsInGameOverlayVisible = !_vm.IsInGameOverlayVisible));
        _trayToggleLockItem = new WinForms.ToolStripMenuItem("开启/解锁局内鼠标穿透", null, (_, _) =>
            Dispatcher.Invoke(() => _vm.IsClickThroughLocked = !_vm.IsClickThroughLocked));
        _trayToggleCompactItem = new WinForms.ToolStripMenuItem("切换局内精简模式", null, (_, _) =>
            Dispatcher.Invoke(() => _vm.IsCompactMode = !_vm.IsCompactMode));
        _trayScanAugmentsItem = new WinForms.ToolStripMenuItem("识别海克斯选卡浮标", null, (_, _) =>
            Dispatcher.Invoke(() => _ = _vm.ToggleOrScanAugmentOverlayAsync()));

        menu.Items.Add(_trayToggleOverlayItem);
        menu.Items.Add(_trayToggleLockItem);
        menu.Items.Add(_trayToggleCompactItem);
        menu.Items.Add(_trayScanAugmentsItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("重置局内出装窗位置", null, (_, _) => OnRequestResetInGameOverlayPosition());
        menu.Items.Add("退出海克斯宝石", null, (_, _) => Dispatcher.BeginInvoke(new Action(RequestExplicitExit)));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                Dispatcher.Invoke(RestoreAndActivateMainWindow);
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreAndActivateMainWindow);
        RefreshTrayLabels();
    }

    private void RefreshTrayLabels()
    {
        if (_trayIcon is null) return;
        ClientSettings s = _vm.CurrentSettings;
        if (_trayToggleOverlayItem is not null)
            _trayToggleOverlayItem.Text = $"{(_vm.IsInGameOverlayVisible ? "隐藏" : "显示")}局内出装窗 ({s.HotkeyToggle})";
        if (_trayToggleLockItem is not null)
            _trayToggleLockItem.Text = $"{(_vm.IsClickThroughLocked ? "解锁" : "开启")}局内鼠标穿透 ({s.HotkeyLock})";
        if (_trayToggleCompactItem is not null)
            _trayToggleCompactItem.Text = $"{(_vm.IsCompactMode ? "展开" : "精简")}局内出装模式 ({s.HotkeyCompact})";
        if (_trayScanAugmentsItem is not null)
            _trayScanAugmentsItem.Text = $"识别海克斯选卡浮标 ({s.HotkeyScanAugments})";
    }

    private void RestoreAndActivateMainWindow()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(RestoreAndActivateMainWindow);
            return;
        }

        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        try
        {
            Topmost = true;
            Activate();
        }
        finally
        {
            Topmost = false;
        }
        Focus();
    }

    public void PrepareForSystemShutdown() => Volatile.Write(ref _explicitExitRequested, true);

    private void NavRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is System.Windows.Controls.RadioButton rb
            && int.TryParse(rb.CommandParameter?.ToString(), out int idx)
            && _vm.ActiveNavIndex != idx
            && _vm.SelectNavCommand.CanExecute(rb.CommandParameter))
        {
            _vm.SelectNavCommand.Execute(rb.CommandParameter);
        }
    }

    public void ShowMainFromExternalSignal()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(RestoreAndActivateMainWindow));
    }

    public void RequestExplicitExit()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RequestExplicitExit));
            return;
        }

        Volatile.Write(ref _explicitExitRequested, true);
        if (!IsLoaded)
            Show();
        Close();
    }

    private void HideToTray(bool showFirstHint)
    {
        if (Volatile.Read(ref _explicitExitRequested) || _isClosing) return;
        PersistBoundsIfNormal();
        Hide();
        DiagnosticLogger.Info("WINDOW", $"MainWindow hidden to tray (showHint={showFirstHint})");

        if (showFirstHint && !_trayHintShown && _trayIcon is not null)
        {
            _trayHintShown = true;
            try
            {
                _trayIcon.ShowBalloonTip(
                    2500,
                    "海克斯宝石已收起到系统托盘",
                    "热键与局内浮窗仍在后台运行，点击托盘图标可重新打开，右键菜单可彻底退出。",
                    WinForms.ToolTipIcon.Info);
            }
            catch { }
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
            return;
        }
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e) => ToggleMaximizeRestore();
    private void ToggleMaximizeRestore() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void HideToTrayButton_Click(object sender, RoutedEventArgs e) => HideToTray(showFirstHint: false);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!Volatile.Read(ref _explicitExitRequested))
        {
            e.Cancel = true;
            // WPF throws InvalidOperationException if Hide()/Visibility is changed synchronously
            // inside WmClose; defer HideToTray() until right after Closing returns.
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Normal,
                new Action(() => HideToTray(showFirstHint: true)));
            return;
        }

        if (_isClosing) return;
        _isClosing = true;
        PersistBoundsIfNormal();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _inGameOverlay.PrepareExplicitClose();
        _augmentOverlay.PrepareExplicitClose();
        try { _inGameOverlay.Close(); } catch { }
        try { _augmentOverlay.Close(); } catch { }
        try { _hotkeys.Dispose(); } catch { }
        try { _vm.Dispose(); } catch { }
        if (_trayIcon is not null)
        {
            try
            {
                _trayIcon.Visible = false;
                WinForms.ContextMenuStrip? menu = _trayIcon.ContextMenuStrip;
                _trayIcon.ContextMenuStrip = null;
                menu?.Dispose();
                _trayIcon.Dispose();
            }
            catch { }
            _trayIcon = null;
        }
        DiagnosticLogger.Info("EXIT", "MainWindow closed cleanly; shutting down application.");
        if (System.Windows.Application.Current is App desktopApp && desktopApp.IsDesktopMainSession)
        {
            desktopApp.RequestDesktopShutdown(0);
        }
    }

    private static Drawing.Icon LoadEmbeddedAppIcon()
    {
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("HexGem.Resources.haidou.ico");
            if (stream is not null)
                return new Drawing.Icon(stream);
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }
}
