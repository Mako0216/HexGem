using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HexGem.Services;

namespace HexGem;

/// <summary>
/// Full-canvas transparent click-through overlay that floats matched win rate and recommendation
/// badges right above the 3 ARAM Mayhem augment choice cards on screen.
/// </summary>
public partial class AugmentOverlayWindow : Window
{
    private const int MaxCards = 4;

    private readonly Border[] _cardBadges = new Border[MaxCards];
    private readonly TextBlock[] _nameTexts = new TextBlock[MaxCards];
    private readonly TextBlock[] _winRateTexts = new TextBlock[MaxCards];
    private readonly TextBlock[] _pickRateTexts = new TextBlock[MaxCards];
    private readonly Border[] _comboBanners = new Border[MaxCards];
    private readonly TextBlock[] _comboTitleTexts = new TextBlock[MaxCards];
    private readonly TextBlock[] _comboMetricTexts = new TextBlock[MaxCards];
    private readonly TextBlock[] _comboSummaryTexts = new TextBlock[MaxCards];
    private readonly Border[] _specialBadges = new Border[MaxCards];
    private readonly Border[] _trapBadges = new Border[MaxCards];
    private readonly TextBlock[] _noteTexts = new TextBlock[MaxCards];
    private readonly Dictionary<(int W, int H, int SlotCount), (double AnchorBottomY, double[] CenterRatios)> _lockedLayoutByKey = new();
    private bool _stylesApplied;
    private bool _allowExplicitClose;

    public int VisibleBadgeCount { get; private set; }

    public void PrepareExplicitClose() => _allowExplicitClose = true;

    public void ResetPositionLock() => _lockedLayoutByKey.Clear();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowExplicitClose)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(HideAugments));
            return;
        }
        base.OnClosing(e);
    }

    public AugmentOverlayWindow()
    {
        InitializeComponent();
        for (int i = 0; i < MaxCards; i++) BuildCardBadge(i);
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (_stylesApplied) return;
        _stylesApplied = true;
        Win32OverlayHelper.SetOverlayStyles(this, clickThrough: true);
    }

    public void ShowAugments(
        System.Drawing.Rectangle gameBoundsPx,
        IReadOnlyList<AugmentChoiceEvaluation> cards)
    {
        Rect gameBoundsDip = PhysicalToDipRect(gameBoundsPx);
        int preW = (int)Math.Round(Math.Max(1, gameBoundsDip.Width));
        int preH = (int)Math.Round(Math.Max(1, gameBoundsDip.Height));
        int slotCount = cards.Count >= 4 ? 4 : 3;

        Left = gameBoundsDip.Left;
        Top = gameBoundsDip.Top;
        Width = Math.Max(1, gameBoundsDip.Width);
        Height = Math.Max(1, gameBoundsDip.Height);

        UpdateCards(cards);
        Win32OverlayHelper.ShowOverlayNoActivate(this);

        // Once Window.Show() initializes our own PresentationSource, re-sync DPI bounds cleanly
        Rect syncedDip = PhysicalToDipRect(gameBoundsPx);
        if (Math.Abs(syncedDip.Left - Left) > 0.5 ||
            Math.Abs(syncedDip.Top - Top) > 0.5 ||
            Math.Abs(syncedDip.Width - Width) > 0.5 ||
            Math.Abs(syncedDip.Height - Height) > 0.5)
        {
            _lockedLayoutByKey.Remove((preW, preH, slotCount));
            Left = syncedDip.Left;
            Top = syncedDip.Top;
            Width = Math.Max(1, syncedDip.Width);
            Height = Math.Max(1, syncedDip.Height);
            UpdateCards(cards);
        }
    }

    public void HideAugments()
    {
        for (int i = 0; i < MaxCards; i++)
            _cardBadges[i].Visibility = Visibility.Collapsed;

        VisibleBadgeCount = 0;
        if (IsVisible) Hide();
    }

    private void BuildCardBadge(int index)
    {
        var nameText = new TextBlock { Style = (Style)FindResource("NameTextStyle") };
        var winRateText = new TextBlock { Style = (Style)FindResource("WinRateTextStyle"), Margin = new Thickness(0, 2, 0, 0) };
        var pickRateText = new TextBlock { Style = (Style)FindResource("PickRateTextStyle"), Margin = new Thickness(0, 1, 0, 0) };
        var noteText = new TextBlock { Style = (Style)FindResource("NoteTextStyle") };

        var comboTitle = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = ComboLine1Brush,
            TextWrapping = TextWrapping.Wrap
        };
        var comboMetric = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = ComboLine2Brush,
            Margin = new Thickness(0, 1, 0, 0)
        };
        var comboSummary = new TextBlock
        {
            FontSize = 10,
            Foreground = ComboLine3Brush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0)
        };
        var comboStack = new StackPanel();
        comboStack.Children.Add(comboTitle);
        comboStack.Children.Add(comboMetric);
        comboStack.Children.Add(comboSummary);
        var comboBanner = new Border
        {
            Background = ComboBannerBackgroundBrush,
            BorderBrush = ComboBannerBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(0, 4, 0, 0),
            Child = comboStack,
            Visibility = Visibility.Collapsed
        };

        var specialText = new TextBlock
        {
            Text = "★ 特别推荐",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(9, 20, 40))
        };
        var specialBadge = new Border
        {
            Style = (Style)FindResource("SpecialBadgeStyle"),
            Child = specialText,
            Visibility = Visibility.Collapsed
        };

        var trapText = new TextBlock
        {
            Text = "⚠ 陷阱避坑",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = System.Windows.Media.Brushes.White
        };
        var trapBadge = new Border
        {
            Style = (Style)FindResource("TrapBadgeStyle"),
            Child = trapText,
            Visibility = Visibility.Collapsed
        };

        var stack = new StackPanel();
        stack.Children.Add(nameText);
        stack.Children.Add(winRateText);
        stack.Children.Add(pickRateText);
        stack.Children.Add(comboBanner);
        stack.Children.Add(specialBadge);
        stack.Children.Add(trapBadge);
        stack.Children.Add(noteText);

        var badge = new Border
        {
            Style = (Style)FindResource("CardBadgeStyle"),
            Child = stack,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        _cardBadges[index] = badge;
        _nameTexts[index] = nameText;
        _winRateTexts[index] = winRateText;
        _pickRateTexts[index] = pickRateText;
        _comboBanners[index] = comboBanner;
        _comboTitleTexts[index] = comboTitle;
        _comboMetricTexts[index] = comboMetric;
        _comboSummaryTexts[index] = comboSummary;
        _specialBadges[index] = specialBadge;
        _trapBadges[index] = trapBadge;
        _noteTexts[index] = noteText;

        RootCanvas.Children.Add(badge);
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateComboBannerBackground()
    {
        var gradient = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 0)
        };
        gradient.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(230, 67, 56, 202), 0.0));
        gradient.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(225, 13, 148, 136), 1.0));
        gradient.Freeze();
        return gradient;
    }

    private static readonly SolidColorBrush HeroWinrateBrush = CreateFrozenBrush(52, 211, 153);
    private static readonly SolidColorBrush GlobalWinrateBrush = CreateFrozenBrush(251, 191, 36);
    private static readonly SolidColorBrush FallbackHeaderBrush = CreateFrozenBrush(200, 170, 110);
    private static readonly SolidColorBrush SpecialBorderBrush = CreateFrozenBrush(10, 200, 185);
    private static readonly SolidColorBrush TrapBorderBrush = CreateFrozenBrush(239, 68, 68);
    private static readonly SolidColorBrush DefaultBorderBrush = CreateFrozenBrush(138, 122, 90);
    private static readonly SolidColorBrush ComboActiveCardBorderBrush = CreateFrozenBrush(56, 189, 248);
    private static readonly SolidColorBrush ComboBannerBorderBrush = CreateFrozenBrush(168, 85, 247);
    private static readonly SolidColorBrush ComboLine1Brush = CreateFrozenBrush(248, 250, 252);
    private static readonly SolidColorBrush ComboLine2Brush = CreateFrozenBrush(165, 243, 252);
    private static readonly SolidColorBrush ComboLine3Brush = CreateFrozenBrush(226, 232, 240);
    private static readonly LinearGradientBrush ComboBannerBackgroundBrush = CreateComboBannerBackground();

    private void UpdateCards(IReadOnlyList<AugmentChoiceEvaluation>? cards)
    {
        int slotCount = cards is not null && cards.Count >= 4 ? 4 : 3;
        double cardWidth = Math.Max(slotCount >= 4 ? 142 : 155, Width * (slotCount >= 4 ? 0.132 : 0.145));
        double defaultAnchorTop = Height * 0.185;
        const double badgeGap = 8;

        // Compute one unified vertical row baseline across all visible matched cards
        // so Prismatic/Gold/Silver cards NEVER stagger vertically between slots.
        double? unifiedTopRatio = null;
        int validNamedCount = 0;
        if (cards is not null && cards.Count > 0)
        {
            var topCandidates = new List<double>(cards.Count);
            for (int i = 0; i < cards.Count && i < MaxCards; i++)
            {
                AugmentChoiceEvaluation? c = cards[i];
                if (c is null || string.IsNullOrWhiteSpace(c.MatchedName)) continue;
                validNamedCount++;
                if (c.CardTopRatio is double tr && !double.IsNaN(tr) && !double.IsInfinity(tr))
                    topCandidates.Add(tr);
            }

            if (topCandidates.Count > 0)
            {
                topCandidates.Sort();
                unifiedTopRatio = topCandidates[topCandidates.Count / 2];
            }
        }

        var layoutKey = ((int)Math.Round(Math.Max(1, Width)), (int)Math.Round(Math.Max(1, Height)), slotCount);
        double effectiveAnchorBottomY;
        double[] centerRatios;

        if (_lockedLayoutByKey.TryGetValue(layoutKey, out var locked))
        {
            effectiveAnchorBottomY = locked.AnchorBottomY;
            centerRatios = locked.CenterRatios;
        }
        else
        {
            effectiveAnchorBottomY = unifiedTopRatio.HasValue
                ? Height * Math.Max(0.06, unifiedTopRatio.Value - 0.175)
                : defaultAnchorTop;

            double[] defaultCenters = AugmentScreenOcrService.GetDefaultCardCenterRatios(slotCount);
            centerRatios = new double[slotCount];
            for (int i = 0; i < slotCount; i++)
            {
                double? detectedX = cards is not null && i < cards.Count ? cards[i]?.CardCenterXRatio : null;
                centerRatios[i] = detectedX is double cx && !double.IsNaN(cx) && !double.IsInfinity(cx)
                    ? cx
                    : (i < defaultCenters.Length ? defaultCenters[i] : 0.5);
            }

            // Lock once on first complete (>= 3 cards) render for this resolution + card-count layout so rerolls never jump
            if (validNamedCount >= 3 && unifiedTopRatio.HasValue)
            {
                _lockedLayoutByKey[layoutKey] = (effectiveAnchorBottomY, centerRatios);
            }
        }

        int visibleCount = 0;
        for (int i = 0; i < MaxCards; i++)
        {
            Border badge = _cardBadges[i];
            AugmentChoiceEvaluation? card = cards?.Count > i ? cards[i] : null;

            if (card is null || string.IsNullOrWhiteSpace(card.MatchedName))
            {
                badge.Visibility = Visibility.Collapsed;
                continue;
            }

            _nameTexts[i].Text = card.MatchedName;

            if (!string.IsNullOrWhiteSpace(card.WinRateText))
            {
                if (card.IsHeroSpecificWinRate)
                {
                    string heroTag = !string.IsNullOrWhiteSpace(card.HeroName) && card.HeroName.Trim().Length <= 4
                        ? card.HeroName.Trim()
                        : "本英雄";
                    _winRateTexts[i].Text = $"{heroTag}胜率 {card.WinRateText}";
                    _winRateTexts[i].Foreground = HeroWinrateBrush;
                }
                else
                {
                    _winRateTexts[i].Text = $"全英雄胜率 {card.WinRateText}";
                    _winRateTexts[i].Foreground = GlobalWinrateBrush;
                }
            }
            else
            {
                _winRateTexts[i].Text = string.IsNullOrWhiteSpace(card.RankBadge)
                    ? (card.RarityLabel ?? "海克斯强化")
                    : $"ARAMKit {card.RankBadge}";
                _winRateTexts[i].Foreground = FallbackHeaderBrush;
            }

            var pickParts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(card.PickRateText))
                pickParts.Add($"选取 {card.PickRateText}");
            if (card.IsLowSample && card.SampleGames is int g)
                pickParts.Add($"低样本({g}局)");
            if (!string.IsNullOrWhiteSpace(card.RankBadge) && !string.IsNullOrWhiteSpace(card.WinRateText))
                pickParts.Add($"推荐 {card.RankBadge}");

            string pickLine = string.Join(" · ", pickParts);
            _pickRateTexts[i].Text = pickLine;
            _pickRateTexts[i].Visibility = string.IsNullOrEmpty(pickLine) ? Visibility.Collapsed : Visibility.Visible;

            if (card.ActiveCombo is { } combo)
            {
                bool compactDpi = Height < 850;
                string tag = combo.IsHeroSpecific ? "本英雄组合" : "全英雄协同";
                _comboTitleTexts[i].Text = $"⚡ {tag}：{combo.PartnerName} + {card.MatchedName}";
                string sign = combo.DeltaPct >= 0 ? "+" : string.Empty;
                _comboMetricTexts[i].Text = $"组合胜率 {combo.ComboWinRatePct:F1}% · 收益 {sign}{combo.DeltaPct:F1}%";
                _comboSummaryTexts[i].TextWrapping = compactDpi ? TextWrapping.NoWrap : TextWrapping.Wrap;
                _comboSummaryTexts[i].TextTrimming = TextTrimming.CharacterEllipsis;
                _comboSummaryTexts[i].Text = combo.EffectSummary ?? string.Empty;
                _comboSummaryTexts[i].Visibility = string.IsNullOrWhiteSpace(combo.EffectSummary)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                _comboBanners[i].Padding = compactDpi ? new Thickness(6, 3, 6, 3) : new Thickness(7, 4, 7, 4);
                _comboBanners[i].Visibility = Visibility.Visible;
            }
            else
            {
                _comboBanners[i].Visibility = Visibility.Collapsed;
            }

            _specialBadges[i].Visibility = card.IsSpecialRecommended ? Visibility.Visible : Visibility.Collapsed;
            _trapBadges[i].Visibility = card.IsTrap ? Visibility.Visible : Visibility.Collapsed;

            if (card.ActiveCombo is not null && !card.IsTrap)
            {
                badge.BorderBrush = ComboActiveCardBorderBrush;
                badge.BorderThickness = new Thickness(2);
            }
            else if (card.IsSpecialRecommended)
            {
                badge.BorderBrush = SpecialBorderBrush;
                badge.BorderThickness = new Thickness(1.5);
            }
            else if (card.IsTrap)
            {
                badge.BorderBrush = TrapBorderBrush;
                badge.BorderThickness = new Thickness(1.5);
            }
            else
            {
                badge.BorderBrush = DefaultBorderBrush;
                badge.BorderThickness = new Thickness(1.5);
            }

            string noteLine = card.Note ?? string.Empty;
            if (!card.IsHeroSpecificWinRate && !string.IsNullOrWhiteSpace(card.WinRateText) && string.IsNullOrWhiteSpace(noteLine))
                noteLine = "当前英雄暂无该符文样本";

            _noteTexts[i].Text = noteLine;
            _noteTexts[i].Visibility = string.IsNullOrWhiteSpace(noteLine) ? Visibility.Collapsed : Visibility.Visible;

            badge.Padding = Height < 850 ? new Thickness(8, 5, 8, 5) : new Thickness(10, 8, 10, 8);
            badge.Width = cardWidth;
            badge.Visibility = Visibility.Visible;
            badge.Measure(new System.Windows.Size(cardWidth, double.PositiveInfinity));
            double measuredH = badge.DesiredSize.Height > 0 ? badge.DesiredSize.Height : 96;

            double fallbackCenterX = i < AugmentScreenOcrService.GetDefaultCardCenterRatios(slotCount).Length
                ? AugmentScreenOcrService.GetDefaultCardCenterRatios(slotCount)[i]
                : 0.5;
            double centerRatio = i < centerRatios.Length ? centerRatios[i] : (card.CardCenterXRatio ?? fallbackCenterX);
            double slotCenterX = Width * centerRatio;

            double left = Math.Max(4, Math.Min(slotCenterX - badge.Width / 2.0, Width - badge.Width - 4));
            // Anchor bottom cleanly at locked AnchorBottomY so taller combo cards grow upward instead of jumping downward
            double top = Math.Max(4, Math.Min(effectiveAnchorBottomY - measuredH - badgeGap, Height - measuredH - 4));

            Canvas.SetLeft(badge, left);
            Canvas.SetTop(badge, top);
            visibleCount++;
        }

        VisibleBadgeCount = visibleCount;
    }

    private Rect PhysicalToDipRect(System.Drawing.Rectangle px)
    {
        PresentationSource? source = PresentationSource.FromVisual(this);
        if (source is null &&
            System.Windows.Application.Current is { } app &&
            app.Dispatcher.CheckAccess() &&
            app.MainWindow is Window mw)
        {
            source = PresentationSource.FromVisual(mw);
        }

        if (source?.CompositionTarget is null)
            return new Rect(px.Left, px.Top, px.Width, px.Height);

        Matrix fromDevice = source.CompositionTarget.TransformFromDevice;
        System.Windows.Point tl = fromDevice.Transform(new System.Windows.Point(px.Left, px.Top));
        System.Windows.Point br = fromDevice.Transform(new System.Windows.Point(px.Right, px.Bottom));
        return new Rect(tl, br);
    }
}
