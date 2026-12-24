using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using HexGem.Services;

namespace HexGem.Controls;

/// <summary>
/// Attached properties for fast, deduplicated, disk-cached image loading on WPF Image, Shape, and Border controls.
/// Because secondary tabs are lazy-instantiated and long leaderboards use UI virtualization, every realized element
/// loads immediately (without fragile IsVisible gating that can miss DataTemplate / overlay transitions).
/// </summary>
public static class CachedImage
{
    private static readonly SolidColorBrush PlaceholderFillBrush = CreatePlaceholderBrush();

    private static SolidColorBrush CreatePlaceholderBrush()
    {
        var b = new SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 36, 56));
        b.Freeze();
        return b;
    }

    public static readonly DependencyProperty SourceUrlProperty =
        DependencyProperty.RegisterAttached(
            "SourceUrl",
            typeof(string),
            typeof(CachedImage),
            new PropertyMetadata(null, OnSourceUrlChanged));

    public static readonly DependencyProperty FillUrlProperty =
        DependencyProperty.RegisterAttached(
            "FillUrl",
            typeof(string),
            typeof(CachedImage),
            new PropertyMetadata(null, OnFillUrlChanged));

    public static readonly DependencyProperty BackgroundUrlProperty =
        DependencyProperty.RegisterAttached(
            "BackgroundUrl",
            typeof(string),
            typeof(CachedImage),
            new PropertyMetadata(null, OnBackgroundUrlChanged));

    public static readonly DependencyProperty DecodeWidthProperty =
        DependencyProperty.RegisterAttached(
            "DecodeWidth",
            typeof(int),
            typeof(CachedImage),
            new PropertyMetadata(64));

    private static readonly DependencyProperty HookedLifecycleProperty =
        DependencyProperty.RegisterAttached(
            "HookedLifecycle",
            typeof(bool),
            typeof(CachedImage),
            new PropertyMetadata(false));

    private static readonly DependencyProperty RequestVersionProperty =
        DependencyProperty.RegisterAttached(
            "RequestVersion",
            typeof(int),
            typeof(CachedImage),
            new PropertyMetadata(0));

    private static readonly DependencyProperty LoadedUrlProperty =
        DependencyProperty.RegisterAttached(
            "LoadedUrl",
            typeof(string),
            typeof(CachedImage),
            new PropertyMetadata(null));

    public static string? GetSourceUrl(DependencyObject obj) => (string?)obj.GetValue(SourceUrlProperty);
    public static void SetSourceUrl(DependencyObject obj, string? value) => obj.SetValue(SourceUrlProperty, value);

    public static string? GetFillUrl(DependencyObject obj) => (string?)obj.GetValue(FillUrlProperty);
    public static void SetFillUrl(DependencyObject obj, string? value) => obj.SetValue(FillUrlProperty, value);

    public static string? GetBackgroundUrl(DependencyObject obj) => (string?)obj.GetValue(BackgroundUrlProperty);
    public static void SetBackgroundUrl(DependencyObject obj, string? value) => obj.SetValue(BackgroundUrlProperty, value);

    public static int GetDecodeWidth(DependencyObject obj) => (int)obj.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(DependencyObject obj, int value) => obj.SetValue(DecodeWidthProperty, value);

    private static void OnSourceUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Image img) return;
        EnsureLifecycleHooks(img);
        TriggerImageLoad(img, e.NewValue as string);
    }

    private static void OnFillUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Shape shape) return;
        EnsureLifecycleHooks(shape);
        TriggerShapeLoad(shape, e.NewValue as string);
    }

    private static void OnBackgroundUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border) return;
        EnsureLifecycleHooks(border);
        TriggerBorderLoad(border, e.NewValue as string);
    }

    private static void EnsureLifecycleHooks(FrameworkElement el)
    {
        if ((bool)el.GetValue(HookedLifecycleProperty)) return;
        el.SetValue(HookedLifecycleProperty, true);
        el.Loaded += OnElementLoadedOrShown;
        el.IsVisibleChanged += OnElementIsVisibleChanged;
    }

    private static void OnElementLoadedOrShown(object sender, RoutedEventArgs e) =>
        RetryIfUnloaded(sender);

    private static void OnElementIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            RetryIfUnloaded(sender);
    }

    private static void RetryIfUnloaded(object sender)
    {
        if (sender is System.Windows.Controls.Image img)
        {
            string? url = GetSourceUrl(img);
            string? loaded = (string?)img.GetValue(LoadedUrlProperty);
            if (!string.IsNullOrWhiteSpace(url) &&
                (img.Source is null || !string.Equals(loaded, url, StringComparison.OrdinalIgnoreCase)))
            {
                TriggerImageLoad(img, url);
            }
        }
        else if (sender is Shape shape)
        {
            string? url = GetFillUrl(shape);
            string? loaded = (string?)shape.GetValue(LoadedUrlProperty);
            if (!string.IsNullOrWhiteSpace(url) &&
                (shape.Fill is not ImageBrush || !string.Equals(loaded, url, StringComparison.OrdinalIgnoreCase)))
            {
                TriggerShapeLoad(shape, url);
            }
        }
        else if (sender is Border border)
        {
            string? url = GetBackgroundUrl(border);
            string? loaded = (string?)border.GetValue(LoadedUrlProperty);
            if (!string.IsNullOrWhiteSpace(url) &&
                (border.Background is not ImageBrush || !string.Equals(loaded, url, StringComparison.OrdinalIgnoreCase)))
            {
                TriggerBorderLoad(border, url);
            }
        }
    }

    private static void TriggerImageLoad(System.Windows.Controls.Image img, string? url)
    {
        int nextVer = (int)img.GetValue(RequestVersionProperty) + 1;
        img.SetValue(RequestVersionProperty, nextVer);

        if (string.IsNullOrWhiteSpace(url))
        {
            img.Source = null;
            img.SetValue(LoadedUrlProperty, null);
            return;
        }

        int decodeW = GetDecodeWidth(img);
        if (ImageCacheService.Shared.TryGetCachedInMemory(url, decodeW, out BitmapSource? cached) && cached is not null)
        {
            img.Source = cached;
            img.SetValue(LoadedUrlProperty, url);
            return;
        }

        img.Source = null;
        img.SetValue(LoadedUrlProperty, null);
        _ = LoadForImageAsync(img, url, decodeW, nextVer);
    }

    private static async System.Threading.Tasks.Task LoadForImageAsync(
        System.Windows.Controls.Image img,
        string url,
        int decodeW,
        int expectedVersion)
    {
        BitmapSource? bmp = await ImageCacheService.Shared.GetImageAsync(url, decodeW).ConfigureAwait(false);
        if (bmp is null) return;

        var disp = img.Dispatcher;
        if (disp is null || disp.HasShutdownStarted) return;

        await disp.InvokeAsync(() =>
        {
            if ((int)img.GetValue(RequestVersionProperty) == expectedVersion)
            {
                img.Source = bmp;
                img.SetValue(LoadedUrlProperty, url);
            }
        });
    }

    private static void TriggerShapeLoad(Shape shape, string? url)
    {
        int nextVer = (int)shape.GetValue(RequestVersionProperty) + 1;
        shape.SetValue(RequestVersionProperty, nextVer);

        if (string.IsNullOrWhiteSpace(url))
        {
            shape.Fill = PlaceholderFillBrush;
            shape.SetValue(LoadedUrlProperty, null);
            return;
        }

        int decodeW = GetDecodeWidth(shape);
        if (ImageCacheService.Shared.TryGetCachedInMemory(url, decodeW, out BitmapSource? cached) && cached is not null)
        {
            shape.Fill = CreateFrozenImageBrush(cached);
            shape.SetValue(LoadedUrlProperty, url);
            return;
        }

        shape.Fill = PlaceholderFillBrush;
        shape.SetValue(LoadedUrlProperty, null);
        _ = LoadForShapeAsync(shape, url, decodeW, nextVer);
    }

    private static async System.Threading.Tasks.Task LoadForShapeAsync(
        Shape shape,
        string url,
        int decodeW,
        int expectedVersion)
    {
        BitmapSource? bmp = await ImageCacheService.Shared.GetImageAsync(url, decodeW).ConfigureAwait(false);
        if (bmp is null) return;

        var disp = shape.Dispatcher;
        if (disp is null || disp.HasShutdownStarted) return;

        await disp.InvokeAsync(() =>
        {
            if ((int)shape.GetValue(RequestVersionProperty) == expectedVersion)
            {
                shape.Fill = CreateFrozenImageBrush(bmp);
                shape.SetValue(LoadedUrlProperty, url);
            }
        });
    }

    private static void TriggerBorderLoad(Border border, string? url)
    {
        int nextVer = (int)border.GetValue(RequestVersionProperty) + 1;
        border.SetValue(RequestVersionProperty, nextVer);

        if (string.IsNullOrWhiteSpace(url))
        {
            border.Background = PlaceholderFillBrush;
            border.SetValue(LoadedUrlProperty, null);
            return;
        }

        int decodeW = GetDecodeWidth(border);
        if (ImageCacheService.Shared.TryGetCachedInMemory(url, decodeW, out BitmapSource? cached) && cached is not null)
        {
            border.Background = CreateFrozenImageBrush(cached);
            border.SetValue(LoadedUrlProperty, url);
            return;
        }

        border.Background = PlaceholderFillBrush;
        border.SetValue(LoadedUrlProperty, null);
        _ = LoadForBorderAsync(border, url, decodeW, nextVer);
    }

    private static async System.Threading.Tasks.Task LoadForBorderAsync(
        Border border,
        string url,
        int decodeW,
        int expectedVersion)
    {
        BitmapSource? bmp = await ImageCacheService.Shared.GetImageAsync(url, decodeW).ConfigureAwait(false);
        if (bmp is null) return;

        var disp = border.Dispatcher;
        if (disp is null || disp.HasShutdownStarted) return;

        await disp.InvokeAsync(() =>
        {
            if ((int)border.GetValue(RequestVersionProperty) == expectedVersion)
            {
                border.Background = CreateFrozenImageBrush(bmp);
                border.SetValue(LoadedUrlProperty, url);
            }
        });
    }

    private static ImageBrush CreateFrozenImageBrush(BitmapSource bmp)
    {
        var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    }
}
