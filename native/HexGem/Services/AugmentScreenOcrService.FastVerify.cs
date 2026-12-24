using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HexGem.Models;

namespace HexGem.Services;

public readonly record struct QuickCardCheckResult(
    bool IsOpen,
    int MatchedCount,
    bool AnyCardChanged);

public sealed partial class AugmentScreenOcrService
{
    internal static class Win32MouseState
    {
        private const int VK_LBUTTON = 0x01;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        public static bool IsLeftButtonDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

        /// <summary>
        /// Passive read-only rising-edge left-mouse press detection (zero hooks, zero game interaction).
        /// </summary>
        public static bool TryReadLeftClickEdge(ref bool wasDown, out int cursorX, out int cursorY)
        {
            cursorX = 0;
            cursorY = 0;

            bool isDown = IsLeftButtonDown();
            bool risingEdge = isDown && !wasDown;
            wasDown = isDown;

            if (!risingEdge) return false;

            if (GetCursorPos(out POINT pt))
            {
                cursorX = pt.X;
                cursorY = pt.Y;
            }
            return true;
        }
    }

    /// <summary>
    /// Returns card slot index 0..slotCount-1 when screen coordinates (cursorX, cursorY) fall inside the clickable
    /// augment card body while excluding bottom reroll dice icons (ry &gt; 0.71).
    /// </summary>
    public static int? TryHitTestAugmentCardSlot(Rectangle canvasPx, int cursorX, int cursorY) =>
        TryHitTestAugmentCardSlot(canvasPx, cursorX, cursorY, slotCount: 3, cardCenterXRatios: null);

    public static int? TryHitTestAugmentCardSlot(
        Rectangle canvasPx,
        int cursorX,
        int cursorY,
        int slotCount,
        IReadOnlyList<double?>? cardCenterXRatios = null)
    {
        if (canvasPx.Width <= 0 || canvasPx.Height <= 0) return null;

        double rx = (cursorX - canvasPx.X) / (double)canvasPx.Width;
        double ry = (cursorY - canvasPx.Y) / (double)canvasPx.Height;
        if (ry < 0.18 || ry > 0.71) return null;

        double k = (16.0 / 9.0) * canvasPx.Height / canvasPx.Width;
        double[] defaults = GetDefaultCardCenterRatios(slotCount);
        int count = Math.Max(slotCount >= 4 ? 4 : 3, cardCenterXRatios?.Count ?? 0);
        if (count > 4) count = 4;

        double halfWidth = count >= 4 ? 0.074 * k : 0.088 * k;

        int? bestSlot = null;
        double bestDist = double.MaxValue;
        for (int i = 0; i < count; i++)
        {
            double centerX = (cardCenterXRatios is not null && i < cardCenterXRatios.Count && cardCenterXRatios[i] is double detected)
                ? detected
                : 0.5 + ((i < defaults.Length ? defaults[i] : 0.5) - 0.5) * k;

            double dist = Math.Abs(rx - centerX);
            if (dist <= halfWidth && dist < bestDist)
            {
                bestDist = dist;
                bestSlot = i;
            }
        }
        return bestSlot;
    }

    /// <summary>
    /// Detects left clicks in the bottom dice-reroll strip below the cards (ry in (0.71, 0.89])
    /// so reroll flip animations do not trigger a transient hide-and-reshow flash.
    /// </summary>
    public static bool IsInRerollDiceZone(Rectangle canvasPx, int cursorX, int cursorY)
    {
        if (canvasPx.Width <= 0 || canvasPx.Height <= 0) return false;
        double rx = (cursorX - canvasPx.X) / (double)canvasPx.Width;
        double ry = (cursorY - canvasPx.Y) / (double)canvasPx.Height;
        return ry > 0.71 && ry <= 0.89 && rx >= 0.10 && rx <= 0.90;
    }

    /// <summary>
    /// Ultra-fast (~15-30ms) title-strip check used ONLY while the overlay is already visible
    /// to detect card dismissal (~instant hide) or dice rerolls without running slow Stage 2 sweep.
    /// </summary>
    public async Task<QuickCardCheckResult> QuickVerifyAugmentScreenStillOpenAsync(
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        IReadOnlyList<string?>? expectedCardNames,
        bool allowScreenFallback,
        CancellationToken ct)
    {
        if (_ocrEngine is null)
            return new QuickCardCheckResult(false, 0, false);

        if (!TryDetectGameCanvas(allowScreenFallback, false, out IntPtr gameHwnd, out Rectangle rawRect, out Rectangle content, out _))
            return new QuickCardCheckResult(false, 0, false);

        using Bitmap? fullBmp = CaptureTargetCanvas(gameHwnd, rawRect, content, verbose: false, out _);
        if (fullBmp is null || fullBmp.Width < MinCanvasWidth || fullBmp.Height < MinCanvasHeight)
            return new QuickCardCheckResult(false, 0, false);

        return await QuickVerifyBitmapAsync(fullBmp, heroGuide, knownAugmentsByName, heroAugmentStats, expectedCardNames, ct)
            .ConfigureAwait(false);
    }

    internal async Task<QuickCardCheckResult> QuickVerifyBitmapAsync(
        Bitmap canvasBmp,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        IReadOnlyList<string?>? expectedCardNames,
        CancellationToken ct)
    {
        if (_ocrEngine is null)
            return new QuickCardCheckResult(false, 0, false);

        int canvasW = canvasBmp.Width;
        int canvasH = canvasBmp.Height;
        double k = (16.0 / 9.0) * canvasH / Math.Max(1, canvasW);
        int slotCount = expectedCardNames?.Count >= 4
            ? 4
            : expectedCardNames?.Count == 3
                ? 3
                : Volatile.Read(ref _preferredSlotCount);

        CalibratedBox[] boxes;
        lock (_calLock)
        {
            boxes = _calibratedBoxesByLayout.TryGetValue((canvasW, canvasH, slotCount), out CalibratedBox[]? cal) && cal.Length == slotCount
                ? cal
                : BuildDefaultTitleBoxes(k, slotCount);
        }

        var matchedNames = new string?[boxes.Length];
        var cachedUpscaled = new Bitmap?[boxes.Length];
        int matchedCount = 0;

        try
        {
            // Pass 1 across only the 3 or 4 title strips (fast contrast boost)
            for (int i = 0; i < boxes.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                Rectangle rect = RatioToPixel(boxes[i], canvasW, canvasH);
                if (rect.Width < 12 || rect.Height < 12) continue;

                using Bitmap? strip = CropBitmap(canvasBmp, rect);
                if (strip is null) continue;

                Bitmap upscaled = ResizeBicubic(strip, 2.0);
                cachedUpscaled[i] = upscaled;

                string text1 = await RecognizeUpscaledStripTextAsync(upscaled, contrastBoost: true, invertThreshold: false, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text1)) continue;

                AugmentChoiceEvaluation eval = _matcher.EvaluateChoice(
                    i, text1, heroGuide, knownAugmentsByName, null, null, heroAugmentStats);
                if (!string.IsNullOrEmpty(eval.MatchedName))
                {
                    matchedNames[i] = eval.MatchedName;
                    matchedCount++;
                }
            }

            // Prismatic glow fallback: if Pass 1 hit 0 strips, reuse cached upscaled bitmaps for Pass 3
            if (matchedCount == 0)
            {
                for (int i = 0; i < boxes.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    Bitmap? upscaled = cachedUpscaled[i];
                    if (upscaled is null || !HasPotentialTitleGlyphPixels(upscaled)) continue;

                    string text3 = await RecognizeUpscaledStripTextAsync(
                        upscaled, contrastBoost: false, invertThreshold: false, ct, prismaticBrightBoost: true).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(text3)) continue;

                    AugmentChoiceEvaluation eval3 = _matcher.EvaluateChoice(
                        i, text3, heroGuide, knownAugmentsByName, null, null, heroAugmentStats);
                    if (!string.IsNullOrEmpty(eval3.MatchedName))
                    {
                        matchedNames[i] = eval3.MatchedName;
                        matchedCount++;
                        break;
                    }
                }
            }
        }
        finally
        {
            for (int i = 0; i < cachedUpscaled.Length; i++)
                cachedUpscaled[i]?.Dispose();
        }

        if (matchedCount == 0)
            return new QuickCardCheckResult(false, 0, false);

        bool anyChanged = false;
        if (expectedCardNames is { Count: > 0 })
        {
            int compareLen = Math.Min(matchedNames.Length, expectedCardNames.Count);
            for (int i = 0; i < compareLen; i++)
            {
                string? expected = expectedCardNames[i];
                string? actual = matchedNames[i];
                if (!string.IsNullOrEmpty(actual) && !string.IsNullOrEmpty(expected) &&
                    !string.Equals(AugmentMatcher.Normalize(actual), AugmentMatcher.Normalize(expected), StringComparison.Ordinal))
                {
                    anyChanged = true;
                    break;
                }
            }
        }

        return new QuickCardCheckResult(true, matchedCount, anyChanged);
    }
}
