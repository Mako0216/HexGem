using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using HexGem.Services;
using HexGem.ViewModels;

namespace HexGem;

public partial class InGameOverlayWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _positionRestored;
    private bool _allowExplicitClose;

    public void PrepareExplicitClose() => _allowExplicitClose = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowExplicitClose)
        {
            // Never allow Alt+F4 / WM_CLOSE to permanently destroy the reusable overlay window
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(HideOverlay));
            return;
        }
        base.OnClosing(e);
    }

    public InGameOverlayWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        DataContext = _vm;

        ApplyOpacity(_vm.WindowOpacity);
        RestorePosition();

        Loaded += (_, _) => _positionRestored = true;
        LocationChanged += OnLocationChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try { Win32OverlayHelper.SetOverlayStyles(this, _vm.IsClickThroughLocked); } catch { }
    }

    private void RestorePosition()
    {
        Rect area = SystemParameters.WorkArea;
        double left = _vm.CurrentSettings.InGameOverlayLeft ?? double.NaN;
        double top = _vm.CurrentSettings.InGameOverlayTop ?? double.NaN;

        if (double.IsNaN(left) || double.IsNaN(top))
        {
            left = area.Right - 416;
            top = area.Top + 60;
        }

        double width = Width > 0 ? Width : 396;
        double maxLeft = Math.Max(area.Left, area.Right - width);
        double maxTop = Math.Max(area.Top, area.Bottom - 160);

        Left = Math.Clamp(left, area.Left, maxLeft);
        Top = Math.Clamp(top, area.Top, maxTop);
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        if (!_positionRestored || IsLoaded == false) return;
        _vm.SaveInGameOverlayBounds(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight);
    }

    public void ApplyClickThrough(bool locked)
    {
        try { Win32OverlayHelper.SetOverlayStyles(this, locked); } catch { }
    }

    public void ApplyOpacity(double opacity)
    {
        if (double.IsNaN(opacity) || double.IsInfinity(opacity)) return;
        Opacity = Math.Clamp(opacity, 0.4, 1.0);
    }

    public void ShowOverlay()
    {
        try
        {
            if (_vm.IsClickThroughLocked)
            {
                Win32OverlayHelper.ShowOverlayNoActivate(this);
            }
            else
            {
                ShowActivated = false;
                if (!IsVisible) Show();
                Topmost = true;
                Win32OverlayHelper.SetOverlayStyles(this, clickThrough: false);
            }
        }
        catch { }
    }

    public void HideOverlay()
    {
        try
        {
            if (IsVisible) Hide();
        }
        catch { }
    }

    public void ResetPosition()
    {
        Rect area = SystemParameters.WorkArea;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        Left = Math.Max(area.Left + 12, area.Right - width - 20);
        Top = area.Top + 60;
        _vm.SaveInGameOverlayBounds(Left, Top, width, ActualHeight);
    }

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm.IsClickThroughLocked) return;
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }
}
