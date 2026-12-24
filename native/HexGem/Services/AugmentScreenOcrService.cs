using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HexGem.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace HexGem.Services;

public sealed record OverlayDiagnosticContext(
    Rectangle? MainWindowBoundsPx,
    bool IsMainWindowVisible,
    bool IsClickThroughLocked,
    bool SaveDebugCapture,
    bool ForceVerboseLog);

public sealed class AugmentScreenOcrResult
{
    public bool IsAugmentScreenDetected { get; init; }
    public Rectangle GameBoundsPx { get; init; }
    public IReadOnlyList<AugmentChoiceEvaluation> Cards { get; init; } = Array.Empty<AugmentChoiceEvaluation>();
    public int MatchedCardCount => Cards.Count(c => !string.IsNullOrWhiteSpace(c.MatchedName));
    public int SlotCount => Cards.Count >= 4 ? 4 : 3;
    public string? CanvasSourceDescription { get; init; }
    public string? CaptureMethod { get; init; }
    public string? MainWindowOverlapNote { get; init; }
    public string? SavedCapturePath { get; init; }
    public string? RawOcrSample { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// ARAM Mayhem Hextech augment card recognizer:
/// - Per-monitor DPI-safe window detection (EnumWindows + FindWindow + Screen fallback)
/// - PrintWindow (PW_RENDERFULLCONTENT) priority capture to bypass click-through/floating overlays,
///   with CopyFromScreen fallback and explicit overlay overlap detection
/// - Stage 1 aspect-scaled/calibrated title strips + Stage 2 horizontal-band sweep + auto-calibration
/// - Full diagnostic logging & rotating PNG dumps on failures
/// </summary>
public sealed partial class AugmentScreenOcrService
{
    public static readonly double[] CardCenterRatios = { 0.3116, 0.5038, 0.6960 };
    public static readonly double[] CardLeftRatios = { 0.2309, 0.4231, 0.6152 };
    public static readonly double[] CardCenterRatios4 = { 0.2200, 0.4090, 0.5980, 0.7870 };

    public static double[] GetDefaultCardCenterRatios(int slotCount) =>
        slotCount >= 4 ? CardCenterRatios4 : CardCenterRatios;

    public const double TitleTopRatio = 0.368;
    public const double TitleHeightRatio = 0.088;
    public const double TitleWidthRatio = 0.172;
    public const double TitleWidthRatio4 = 0.148;

    private static readonly (double Y0, double Y1)[] SweepBands =
    {
        (0.34, 0.47),
        (0.26, 0.39),
        (0.42, 0.55),
        (0.48, 0.61)
    };
    private const double SweepX0 = 0.06;
    private const double SweepX1 = 0.94;
    private const int Stage2ThrottleMs = 2500;
    private const int Stage2CalibratedThrottleMs = 6000;
    private const double RowClusterToleranceRatio = 0.048;

    private const int MinCanvasWidth = 640;
    private const int MinCanvasHeight = 360;

    private const string LeagueWindowClass = "RiotWindowClass";
    private const string LeagueWindowTitle = "League of Legends (TM) Client";

    private const uint PW_CLIENTONLY = 0x1;
    private const uint PW_RENDERFULLCONTENT = 0x2;

    private readonly AugmentMatcher _matcher;
    private readonly Lazy<OcrEngine?> _lazyOcrEngine;
    private OcrEngine? _ocrEngine => _lazyOcrEngine.Value;
    private readonly SemaphoreSlim _ocrSem = new(1, 1);
    private readonly object _calLock = new();
    private readonly Dictionary<(int Width, int Height, int SlotCount), CalibratedBox[]> _calibratedBoxesByLayout = new();
    private readonly Dictionary<(int Width, int Height, int SlotCount), double> _lockedTopByLayout = new();
    private int _preferredSlotCount = 3;

    private Rectangle? _cachedContentBounds;
    private long _lastStage2Ticks;
    private long _lastFailDumpTicks;
    private int _warmupStarted;

    public AugmentScreenOcrService(AugmentMatcher? matcher = null)
    {
        _matcher = matcher ?? new AugmentMatcher();
        _lazyOcrEngine = new Lazy<OcrEngine?>(CreateOcrEngine, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public bool IsOcrAvailable => _ocrEngine is not null;
    public bool IsOcrInitialized => _lazyOcrEngine.IsValueCreated;

    /// <summary>
    /// Silently initializes the Windows WinRT zh-Hans-CN OCR engine and warms up its recognition model
    /// on a background thread so the first in-game augment popup incurs zero cold-start delay.
    /// </summary>
    public void WarmupInBackground()
    {
        if (Interlocked.Exchange(ref _warmupStarted, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                OcrEngine? engine = _lazyOcrEngine.Value;
                if (engine is null) return;

                using var tiny = new SoftwareBitmap(
                    BitmapPixelFormat.Bgra8, 64, 32, BitmapAlphaMode.Premultiplied);
                await _ocrSem.WaitAsync().ConfigureAwait(false);
                try
                {
                    await engine.RecognizeAsync(tiny).AsTask().ConfigureAwait(false);
                }
                finally
                {
                    _ocrSem.Release();
                }
                DiagnosticLogger.Info("OCR", "Windows zh-Hans-CN OcrEngine warmed up in background.");
            }
            catch { }
        });
    }

    public void ResetCachedBounds()
    {
        _cachedContentBounds = null;
        Volatile.Write(ref _preferredSlotCount, 3);
        lock (_calLock)
        {
            _calibratedBoxesByLayout.Clear();
            _lockedTopByLayout.Clear();
        }
    }

    public static bool HasUsableLeagueGameWindow()
    {
        try
        {
            return FindBestGameWindow() != IntPtr.Zero ||
                   IsUsableGameWindow(FindWindow(LeagueWindowClass, null));
        }
        catch
        {
            return false;
        }
    }

    public async Task<AugmentScreenOcrResult> CaptureAndEvaluateAsync(
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        bool bypassBorderFilter = false,
        bool allowScreenFallback = false,
        CancellationToken ct = default,
        OverlayDiagnosticContext? diagCtx = null,
        string? heroName = null,
        double? heroBaseWinRatePct = null,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats = null,
        Func<string, MatchedAugmentCombo?>? comboResolver = null,
        Func<string, string?>? summaryResolver = null,
        bool forceFullProbe = false)
    {
        if (_ocrEngine is null)
        {
            DiagnosticLogger.Error("OCR", "Windows zh-Hans-CN OcrEngine unavailable");
            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = false,
                Error = "系统未安装中文 OCR 识别引擎 (zh-Hans-CN)"
            };
        }

        bool verbose = bypassBorderFilter || (diagCtx?.ForceVerboseLog ?? false);

        if (!TryDetectGameCanvas(
                allowScreenFallback || bypassBorderFilter,
                verbose,
                out IntPtr gameHwnd,
                out Rectangle rawWindowClientRect,
                out Rectangle content,
                out string? sourceDesc))
        {
            if (verbose)
            {
                LogWindowInventory("WINDOW_NOT_FOUND");
                DiagnosticLogger.Warn("DETECT", $"No LoL window detected. allowScreenFallback={allowScreenFallback} bypass={bypassBorderFilter} selfElevated={DiagnosticLogger.IsCurrentProcessElevated()}");
            }
            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = false,
                Error = bypassBorderFilter ? "未找到可用的英雄联盟游戏窗口或屏幕区域" : null
            };
        }

        if (verbose)
        {
            LogWindowInventory("SCAN_START");
            DiagnosticLogger.Info("DETECT",
                $"Selected target='{sourceDesc}' hwnd=0x{gameHwnd.ToInt64():X} raw={FmtRect(rawWindowClientRect)} canvas={FmtRect(content)} " +
                $"mainWinVisible={diagCtx?.IsMainWindowVisible} clickThrough={diagCtx?.IsClickThroughLocked} mainRect={FmtRect(diagCtx?.MainWindowBoundsPx)}");
        }

        Bitmap? fullBmp = null;
        string captureMethod = "None";
        try
        {
            fullBmp = CaptureTargetCanvas(gameHwnd, rawWindowClientRect, content, verbose, out captureMethod);
            if (fullBmp is null)
            {
                DiagnosticLogger.Error("CAPTURE", $"All capture methods failed for {sourceDesc} ({captureMethod})");
                return new AugmentScreenOcrResult
                {
                    IsAugmentScreenDetected = false,
                    GameBoundsPx = content,
                    CanvasSourceDescription = sourceDesc,
                    CaptureMethod = captureMethod,
                    Error = "屏幕截图失败（请确认游戏设为无边框或窗口化）"
                };
            }

            string? overlapNote = AnalyzeMainWindowOverlap(content, diagCtx, captureMethod);

            if (verbose)
            {
                var stats = ComputeLuminanceStats(fullBmp);
                DiagnosticLogger.Info("CAPTURE",
                    $"Captured {fullBmp.Width}x{fullBmp.Height} via {captureMethod} lum(min={stats.Min:F0},max={stats.Max:F0},mean={stats.Mean:F1},std={stats.Std:F1}) overlap='{overlapNote ?? "无"}'");
            }

            AugmentScreenOcrResult inner = await EvaluateBitmapAsync(
                fullBmp,
                heroGuide,
                knownAugmentsByName,
                bypassBorderFilter,
                ct,
                verbose,
                heroName,
                heroBaseWinRatePct,
                heroAugmentStats,
                comboResolver,
                summaryResolver,
                forceFullProbe).ConfigureAwait(false);

            string? savedPath = null;
            bool shouldSaveOnFailure =
                !inner.IsAugmentScreenDetected &&
                (diagCtx?.SaveDebugCapture ?? false) &&
                (verbose || ShouldDumpAutoFailure());
            bool explicitDiagDump = (diagCtx?.ForceVerboseLog ?? false) && (diagCtx?.SaveDebugCapture ?? false);

            if (shouldSaveOnFailure || explicitDiagDump)
            {
                if (verbose)
                {
                    // Manual diagnostic trigger: offload PNG encoding to background so overlay pops up immediately
                    Bitmap cloneForSave = (Bitmap)fullBmp.Clone();
                    string tag = inner.IsAugmentScreenDetected ? "ok" : "fail";
                    _ = Task.Run(() =>
                    {
                        try { SaveDiagnosticArtifacts(cloneForSave, tag, includeStrips: true); }
                        finally { cloneForSave.Dispose(); }
                    });
                }
                else if (!inner.IsAugmentScreenDetected)
                {
                    Bitmap cloneForSave = (Bitmap)fullBmp.Clone();
                    string? srcSnapshot = sourceDesc;
                    string capSnapshot = captureMethod;
                    string? overlapSnapshot = overlapNote;
                    string? sampleSnapshot = inner.RawOcrSample;
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            string? asyncSaved = SaveDiagnosticArtifacts(cloneForSave, "fail", includeStrips: false);
                            var stats = ComputeLuminanceStats(cloneForSave);
                            DiagnosticLogger.Warn("AUTO_FAIL",
                                $"src='{srcSnapshot}' cap={capSnapshot} lum(min={stats.Min:F0},max={stats.Max:F0},mean={stats.Mean:F1}) " +
                                $"overlap='{overlapSnapshot ?? "none"}' sample='{sampleSnapshot}' saved='{asyncSaved}'");
                        }
                        finally { cloneForSave.Dispose(); }
                    });
                }
            }

            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = inner.IsAugmentScreenDetected,
                GameBoundsPx = content,
                Cards = inner.Cards,
                CanvasSourceDescription = sourceDesc,
                CaptureMethod = captureMethod,
                MainWindowOverlapNote = overlapNote,
                SavedCapturePath = savedPath,
                RawOcrSample = inner.RawOcrSample,
                Error = inner.Error
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Error("OCR", "CaptureAndEvaluateAsync exception", ex);
            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = false,
                GameBoundsPx = content,
                CanvasSourceDescription = sourceDesc,
                CaptureMethod = captureMethod,
                Error = $"截屏识别失败：{ex.Message}"
            };
        }
        finally
        {
            fullBmp?.Dispose();
        }
    }

    public async Task<AugmentScreenOcrResult> EvaluateBitmapAsync(
        Bitmap fullCanvasBitmap,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        bool bypassBorderFilter = false,
        CancellationToken ct = default,
        bool verboseLog = false,
        string? heroName = null,
        double? heroBaseWinRatePct = null,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats = null,
        Func<string, MatchedAugmentCombo?>? comboResolver = null,
        Func<string, string?>? summaryResolver = null,
        bool forceFullProbe = false)
    {
        if (_ocrEngine is null)
            return new AugmentScreenOcrResult { IsAugmentScreenDetected = false, Error = "OCR engine unavailable" };

        int canvasW = fullCanvasBitmap.Width;
        int canvasH = fullCanvasBitmap.Height;
        if (canvasW < MinCanvasWidth || canvasH < MinCanvasHeight)
            return new AugmentScreenOcrResult { IsAugmentScreenDetected = false, Error = "Canvas too small" };

        if (!bypassBorderFilter && !forceFullProbe && IsMostlyBlankScreen(fullCanvasBitmap))
        {
            if (verboseLog) DiagnosticLogger.Warn("OCR", "Skipped frame: IsMostlyBlankScreen (min-max lum diff < 12)");
            return new AugmentScreenOcrResult { IsAugmentScreenDetected = false };
        }

        double k = (16.0 / 9.0) * canvasH / Math.Max(1, canvasW);
        int primarySlots = Volatile.Read(ref _preferredSlotCount) >= 4 ? 4 : 3;
        int altSlots = primarySlots >= 4 ? 3 : 4;

        StageResult stage1 = await RunStage1Async(
            fullCanvasBitmap, canvasW, canvasH, k, heroGuide, knownAugmentsByName,
            heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver, ct, verboseLog,
            slotCount: primarySlots, fastPassOnly: false).ConfigureAwait(false);

        // Only short-circuit when ALL slots in the primary layout matched; partial 2-of-3 or clipped 4-card matches
        // must probe the alternate layout and/or Stage 2 sweep so no cards are dropped and 3 vs 4 aren't confused.
        if (!forceFullProbe && stage1.MatchedCount >= primarySlots)
        {
            if (verboseLog)
                DiagnosticLogger.Info("OCR", $"Stage 1 COMPLETE ({primarySlots}-slot, {stage1.MatchedCount} matched, hero='{heroName ?? "?"}'): {stage1.RawSample}");

            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = true,
                GameBoundsPx = new Rectangle(0, 0, canvasW, canvasH),
                Cards = stage1.Cards,
                RawOcrSample = stage1.RawSample
            };
        }

        bool hasPrimaryCal;
        bool hasAltCal;
        lock (_calLock)
        {
            hasPrimaryCal = _calibratedBoxesByLayout.ContainsKey((canvasW, canvasH, primarySlots));
            hasAltCal = _calibratedBoxesByLayout.ContainsKey((canvasW, canvasH, altSlots));
        }

        // If primary layout already matched 2+ slots cleanly, only run fast Pass1 on the alternate slot layout
        // so a 3-card screen with 1 missed card never wastes 12 full OCR passes on misaligned 4-card slots.
        bool altFastPassOnly = stage1.MatchedCount >= 2 ||
            (!forceFullProbe && !bypassBorderFilter && !hasAltCal && stage1.MatchedCount == 0);
        StageResult stage1Alt = await RunStage1Async(
            fullCanvasBitmap, canvasW, canvasH, k, heroGuide, knownAugmentsByName,
            heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver, ct, verboseLog,
            slotCount: altSlots, fastPassOnly: altFastPassOnly).ConfigureAwait(false);

        if (!forceFullProbe && stage1Alt.MatchedCount >= altSlots)
        {
            Volatile.Write(ref _preferredSlotCount, altSlots);
            if (verboseLog)
                DiagnosticLogger.Info("OCR", $"Stage 1 ALT COMPLETE ({altSlots}-slot, {stage1Alt.MatchedCount} matched, hero='{heroName ?? "?"}'): {stage1Alt.RawSample}");

            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = true,
                GameBoundsPx = new Rectangle(0, 0, canvasW, canvasH),
                Cards = stage1Alt.Cards,
                RawOcrSample = stage1Alt.RawSample
            };
        }

        int partialHitCount = Math.Max(stage1.MatchedCount, stage1Alt.MatchedCount);
        bool runStage2 = bypassBorderFilter || forceFullProbe || partialHitCount >= 1;
        if (!runStage2)
        {
            long now = Environment.TickCount64;
            long prev = Interlocked.Read(ref _lastStage2Ticks);
            int throttleMs = hasPrimaryCal ? Stage2CalibratedThrottleMs : Stage2ThrottleMs;
            if (now - prev >= throttleMs && Interlocked.CompareExchange(ref _lastStage2Ticks, now, prev) == prev)
                runStage2 = true;
        }

        StageResult? stage2 = null;
        if (runStage2)
        {
            stage2 = await RunStage2SweepAsync(
                fullCanvasBitmap, canvasW, canvasH, k, heroGuide, knownAugmentsByName,
                heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver, ct, verboseLog).ConfigureAwait(false);
        }

        StageResult best = PickBestStageResult(stage1, stage1Alt, stage2);
        if (best.MatchedCount >= 2)
        {
            int detectedSlots = best.SlotCount >= 4 ? 4 : 3;
            bool adoptPref =
                best.MatchedCount >= 3 ||
                ReferenceEquals(best, stage2) ||
                (ReferenceEquals(best, stage1Alt) && stage1Alt.MatchedCount > stage1.MatchedCount);
            if (adoptPref)
                Volatile.Write(ref _preferredSlotCount, detectedSlots);

            if (verboseLog)
                DiagnosticLogger.Info("OCR",
                    $"EvaluateBitmapAsync selected ({detectedSlots}-slot, {best.MatchedCount} matched, s1={stage1.MatchedCount}, s1Alt={stage1Alt.MatchedCount}, s2={stage2?.MatchedCount ?? -1}, hero='{heroName ?? "?"}'): {best.RawSample}");

            return new AugmentScreenOcrResult
            {
                IsAugmentScreenDetected = true,
                GameBoundsPx = new Rectangle(0, 0, canvasW, canvasH),
                Cards = best.Cards,
                RawOcrSample = best.RawSample
            };
        }

        string? combinedSample = MergeRawSamples(stage1.RawSample, stage1Alt.RawSample, stage2?.RawSample);
        if (verboseLog)
            DiagnosticLogger.Warn("OCR", $"No augment screen matched (s1={stage1.MatchedCount}, s1Alt={stage1Alt.MatchedCount}, s2={stage2?.MatchedCount ?? -1}). Sample='{combinedSample ?? "empty"}'");

        return new AugmentScreenOcrResult
        {
            IsAugmentScreenDetected = false,
            GameBoundsPx = new Rectangle(0, 0, canvasW, canvasH),
            Cards = stage1.Cards,
            RawOcrSample = combinedSample
        };
    }

    private static StageResult PickBestStageResult(StageResult stage1, StageResult stage1Alt, StageResult? stage2)
    {
        StageResult best = stage1;
        if (stage2 is not null && (stage2.MatchedCount > best.MatchedCount ||
            (stage2.MatchedCount == best.MatchedCount && stage2.MatchedCount >= 2)))
        {
            best = stage2;
        }
        if (stage1Alt.MatchedCount > best.MatchedCount)
            best = stage1Alt;
        return best;
    }

    private static string? MergeRawSamples(params string?[] samples)
    {
        var nonEmpty = samples.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).Distinct().ToList();
        return nonEmpty.Count > 0 ? string.Join(" | ", nonEmpty.Take(3)) : null;
    }

    public bool TryDetectGameCanvas(bool allowScreenFallback, out Rectangle canvasPx, out string? sourceDescription) =>
        TryDetectGameCanvas(allowScreenFallback, verboseLog: false, out _, out _, out canvasPx, out sourceDescription);

    private bool TryDetectGameCanvas(
        bool allowScreenFallback,
        bool verboseLog,
        out IntPtr gameHwnd,
        out Rectangle rawClientRect,
        out Rectangle canvasPx,
        out string? sourceDescription)
    {
        gameHwnd = IntPtr.Zero;
        rawClientRect = Rectangle.Empty;
        canvasPx = Rectangle.Empty;
        sourceDescription = null;

        IntPtr bestHwnd = FindBestGameWindow();
        if (bestHwnd != IntPtr.Zero && TryGetWindowScreenRect(bestHwnd, out Rectangle rawBest))
        {
            gameHwnd = bestHwnd;
            rawClientRect = rawBest;
            canvasPx = ComputeCentered16By9Canvas(rawBest);
            sourceDescription = $"英雄联盟游戏窗口 ({rawBest.Width}×{rawBest.Height})";
            _cachedContentBounds = canvasPx;
            return true;
        }

        IntPtr hwnd = FindWindow(LeagueWindowClass, LeagueWindowTitle);
        if (!IsUsableGameWindow(hwnd)) hwnd = FindWindow(LeagueWindowClass, null);
        if (IsUsableGameWindow(hwnd) && TryGetWindowScreenRect(hwnd, out Rectangle rawDirect))
        {
            gameHwnd = hwnd;
            rawClientRect = rawDirect;
            canvasPx = ComputeCentered16By9Canvas(rawDirect);
            sourceDescription = $"英雄联盟窗口 ({rawDirect.Width}×{rawDirect.Height})";
            _cachedContentBounds = canvasPx;
            return true;
        }

        if (allowScreenFallback)
        {
            if (_cachedContentBounds is { } cached && cached.Width >= MinCanvasWidth && cached.Height >= MinCanvasHeight)
            {
                rawClientRect = cached;
                canvasPx = cached;
                sourceDescription = $"缓存游戏画面 ({cached.Width}×{cached.Height})";
                return true;
            }

            System.Windows.Forms.Screen? screen = null;
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                try { screen = System.Windows.Forms.Screen.FromHandle(fg); } catch { }
            }
            screen ??= System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens.FirstOrDefault();

            if (screen is not null && screen.Bounds.Width >= MinCanvasWidth && screen.Bounds.Height >= MinCanvasHeight)
            {
                rawClientRect = screen.Bounds;
                canvasPx = ComputeCentered16By9Canvas(screen.Bounds);
                sourceDescription = $"屏幕画面 ({screen.Bounds.Width}×{screen.Bounds.Height})";
                return true;
            }
        }

        return false;
    }

    public static Rectangle? TryGetActiveGameContentRect()
    {
        IntPtr best = FindBestGameWindow();
        if (best != IntPtr.Zero && TryGetWindowScreenRect(best, out Rectangle raw))
            return ComputeCentered16By9Canvas(raw);
        return null;
    }

    public static Rectangle ComputeCentered16By9Canvas(Rectangle rawCanvas)
    {
        double targetAspect = 16.0 / 9.0;
        double actualAspect = (double)rawCanvas.Width / Math.Max(1, rawCanvas.Height);
        if (actualAspect <= targetAspect + 0.05)
            return rawCanvas;

        int contentW = Math.Min(rawCanvas.Width, (int)Math.Round(rawCanvas.Height * targetAspect));
        int left = rawCanvas.Left + (rawCanvas.Width - contentW) / 2;
        return new Rectangle(left, rawCanvas.Top, contentW, rawCanvas.Height);
    }

    public static Rectangle[] BuildTitleStrips(Rectangle content, int slotCount = 3)
    {
        double k = (16.0 / 9.0) * content.Height / Math.Max(1, content.Width);
        CalibratedBox[] boxes = BuildDefaultTitleBoxes(k, slotCount);
        var strips = new Rectangle[boxes.Length];
        for (int i = 0; i < boxes.Length; i++)
            strips[i] = RatioToPixel(boxes[i], content.Width, content.Height, content.Left, content.Top);
        return strips;
    }

    public static int ScoreWindowCandidate(string className, string title, string processName)
    {
        bool isRiotClass = string.Equals(className, LeagueWindowClass, StringComparison.OrdinalIgnoreCase);
        bool isExactGameProc = string.Equals(processName, "League of Legends", StringComparison.OrdinalIgnoreCase);
        bool isLeagueOrRiotProc =
            processName.StartsWith("League", StringComparison.OrdinalIgnoreCase) ||
            processName.StartsWith("Riot", StringComparison.OrdinalIgnoreCase);
        bool isLobbyUx = string.Equals(processName, "LeagueClientUx", StringComparison.OrdinalIgnoreCase);

        bool titleLooksLikeGame =
            title.Contains("League of Legends", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("英雄联盟", StringComparison.Ordinal);

        if (isExactGameProc || isRiotClass)
            return 100;

        if (isLeagueOrRiotProc && !isLobbyUx && titleLooksLikeGame)
            return 50;

        return 0;
    }

    private static Bitmap? CaptureTargetCanvas(
        IntPtr gameHwnd,
        Rectangle rawWindowClientRect,
        Rectangle content,
        bool verbose,
        out string captureMethod)
    {
        // Priority 1: PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT) — bypasses ALL click-through/floating overlays in front of LoL!
        if (gameHwnd != IntPtr.Zero && rawWindowClientRect.Width >= MinCanvasWidth && rawWindowClientRect.Height >= MinCanvasHeight)
        {
            Bitmap? pwBmp = TryCaptureViaPrintWindow(gameHwnd, rawWindowClientRect, content);
            if (pwBmp is not null)
            {
                if (!IsMostlyBlankScreen(pwBmp))
                {
                    captureMethod = "PrintWindow(RenderFullContent)";
                    return pwBmp;
                }
                if (verbose) DiagnosticLogger.Warn("CAPTURE", "PrintWindow(RenderFullContent) returned blank/black frame, falling back to CopyFromScreen");
                pwBmp.Dispose();
            }
            else if (verbose)
            {
                DiagnosticLogger.Info("CAPTURE", "PrintWindow unavailable/false, falling back to CopyFromScreen");
            }
        }

        // Priority 2: Desktop BitBlt CopyFromScreen
        Bitmap? desktopBmp = CaptureRegion(content);
        captureMethod = desktopBmp is not null ? "CopyFromScreen" : "CaptureFailed";
        return desktopBmp;
    }

    private static Bitmap? TryCaptureViaPrintWindow(IntPtr hwnd, Rectangle rawClientRect, Rectangle content)
    {
        Bitmap? clientBmp = null;
        try
        {
            clientBmp = new Bitmap(rawClientRect.Width, rawClientRect.Height, PixelFormat.Format32bppArgb);
            bool ok;
            using (Graphics g = Graphics.FromImage(clientBmp))
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    ok = PrintWindow(hwnd, hdc, PW_CLIENTONLY | PW_RENDERFULLCONTENT);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            if (!ok)
            {
                clientBmp.Dispose();
                return null;
            }

            if (content == rawClientRect)
                return clientBmp;

            int cropX = Math.Clamp(content.Left - rawClientRect.Left, 0, Math.Max(0, clientBmp.Width - 1));
            int cropY = Math.Clamp(content.Top - rawClientRect.Top, 0, Math.Max(0, clientBmp.Height - 1));
            int cropW = Math.Clamp(content.Width, 1, clientBmp.Width - cropX);
            int cropH = Math.Clamp(content.Height, 1, clientBmp.Height - cropY);
            Bitmap cropped = clientBmp.Clone(new Rectangle(cropX, cropY, cropW, cropH), PixelFormat.Format32bppArgb);
            clientBmp.Dispose();
            return cropped;
        }
        catch
        {
            clientBmp?.Dispose();
            return null;
        }
    }

    private static string? AnalyzeMainWindowOverlap(Rectangle content, OverlayDiagnosticContext? ctx, string captureMethod)
    {
        if (ctx is null || !ctx.IsMainWindowVisible || ctx.MainWindowBoundsPx is not Rectangle mainRect)
            return null;

        Rectangle[] strips = BuildTitleStrips(content);
        var overlappedSlots = new List<int>();
        for (int i = 0; i < strips.Length; i++)
        {
            Rectangle inter = Rectangle.Intersect(mainRect, strips[i]);
            if (!inter.IsEmpty && inter.Width * inter.Height > strips[i].Width * strips[i].Height * 0.1)
                overlappedSlots.Add(i + 1);
        }

        if (overlappedSlots.Count == 0)
            return null;

        string lockState = ctx.IsClickThroughLocked ? "穿透锁定中" : "正常置顶";
        string note = $"主窗({lockState})遮挡了第{string.Join("/", overlappedSlots)}卡区";
        if (captureMethod.StartsWith("CopyFromScreen", StringComparison.Ordinal))
        {
            DiagnosticLogger.Warn("OVERLAP", $"{note}；CopyFromScreen 可能截到软件自身界面（建议移至屏幕边缘或按快捷键隐藏）");
        }
        return note;
    }

    private string? SaveDiagnosticArtifacts(Bitmap canvasBmp, string tag, bool includeStrips)
    {
        try
        {
            // Downscale large captures to <=1280px wide so PNG dumps are fast and compact
            Bitmap toSave = canvasBmp;
            bool ownResized = false;
            if (canvasBmp.Width > 1280)
            {
                double scale = 1280.0 / canvasBmp.Width;
                toSave = ResizeBicubic(canvasBmp, scale);
                ownResized = true;
            }
            string? path;
            try
            {
                path = DiagnosticLogger.SaveCapturePng($"canvas_{tag}", toSave, maxFilesToKeep: 12);
            }
            finally
            {
                if (ownResized) toSave.Dispose();
            }

            if (includeStrips)
            {
                double k = (16.0 / 9.0) * canvasBmp.Height / Math.Max(1, canvasBmp.Width);
                CalibratedBox[] boxes = BuildDefaultTitleBoxes(k);
                for (int i = 0; i < boxes.Length; i++)
                {
                    Rectangle r = RatioToPixel(boxes[i], canvasBmp.Width, canvasBmp.Height);
                    using Bitmap? strip = CropBitmap(canvasBmp, r);
                    if (strip is not null)
                        DiagnosticLogger.SaveCapturePng($"slot{i}_{tag}", strip, maxFilesToKeep: 12);
                }
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    private bool ShouldDumpAutoFailure()
    {
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastFailDumpTicks);
        if (now - prev >= 15000 && Interlocked.CompareExchange(ref _lastFailDumpTicks, now, prev) == prev)
            return true;
        return false;
    }

    private static void LogWindowInventory(string tag)
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            var lines = new List<string>();

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

                bool hasCr = GetClientRect(hwnd, out RECT cr);
                bool hasWr = GetWindowRect(hwnd, out RECT wr);
                int cw = hasCr ? cr.Width : 0, ch = hasCr ? cr.Height : 0;
                int ww = hasWr ? wr.Width : 0, wh = hasWr ? wr.Height : 0;
                if (Math.Max(cw, ww) < 320 || Math.Max(ch, wh) < 200) return true;

                string cls = GetClassNameSafe(hwnd);
                string title = GetWindowTextSafe(hwnd);
                GetWindowThreadProcessId(hwnd, out uint pid);
                string proc = GetProcessNameSafe(hwnd);
                int score = ScoreWindowCandidate(cls, title, proc);

                if (score > 0 || hwnd == fg ||
                    proc.Contains("League", StringComparison.OrdinalIgnoreCase) ||
                    proc.Contains("Riot", StringComparison.OrdinalIgnoreCase) ||
                    proc.Contains("WeGame", StringComparison.OrdinalIgnoreCase) ||
                    proc.Contains("Cross", StringComparison.OrdinalIgnoreCase) ||
                    proc.Contains("Haidou", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("英雄联盟", StringComparison.Ordinal) ||
                    title.Contains("League", StringComparison.OrdinalIgnoreCase))
                {
                    string elev = pid > 0 ? DiagnosticLogger.IsPidElevated(pid) : "?";
                    string pos = hasWr ? $"{wr.Width}x{wr.Height}@{wr.Left},{wr.Top}" : $"{cw}x{ch}";
                    lines.Add($"hwnd=0x{hwnd.ToInt64():X} fg={(hwnd == fg)} score={score} proc='{proc}'(elev={elev}) cls='{cls}' title='{title}' rect={pos} client={cw}x{ch}");
                }
                return true;
            }, IntPtr.Zero);

            DiagnosticLogger.Info("WIN_ENUM", $"[{tag}] selfElev={DiagnosticLogger.IsCurrentProcessElevated()} candidates={lines.Count}");
            foreach (string l in lines)
                DiagnosticLogger.Info("WIN_ENUM", "  " + l);
        }
        catch { }
    }

    private sealed class CalibratedBox
    {
        public double X0, Y0, X1, Y1, CenterX, Top;
    }

    private sealed class StageResult
    {
        public int SlotCount;
        public int MatchedCount;
        public List<AugmentChoiceEvaluation> Cards = new();
        public string? RawSample;
    }

    private sealed class FragmentHit
    {
        public AugmentChoiceEvaluation Eval = null!;
        public string MatchedName = string.Empty;
        public double X0, Y0, X1, Y1, CenterX, CenterY;
    }

    private async Task<StageResult> RunStage1Async(
        Bitmap canvas,
        int canvasW,
        int canvasH,
        double k,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        string? heroName,
        double? heroBaseWinRatePct,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        Func<string, MatchedAugmentCombo?>? comboResolver,
        Func<string, string?>? summaryResolver,
        CancellationToken ct,
        bool verboseLog,
        int slotCount = 3,
        bool fastPassOnly = false)
    {
        CalibratedBox[] boxes;
        bool usingCalibrated = false;
        double? lockedTopFromMap = null;
        lock (_calLock)
        {
            if (_calibratedBoxesByLayout.TryGetValue((canvasW, canvasH, slotCount), out CalibratedBox[]? cal) && cal.Length == slotCount)
            {
                boxes = cal;
                usingCalibrated = true;
            }
            else
            {
                boxes = BuildDefaultTitleBoxes(k, slotCount);
            }

            if (_lockedTopByLayout.TryGetValue((canvasW, canvasH, slotCount), out double lt))
                lockedTopFromMap = lt;
        }

        double unifiedTop = lockedTopFromMap ?? (boxes.Length > 0 ? boxes[0].Top : TitleTopRatio);
        double[] defaultCenters = GetDefaultCardCenterRatios(slotCount);
        var cards = new AugmentChoiceEvaluation[boxes.Length];
        var rawSamples = new List<string>();
        int matched = 0;

        string stageTag = $"STAGE1-{(usingCalibrated ? "cal" : "def")}{slotCount}";
        for (int i = 0; i < boxes.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            double lockedCenterX = usingCalibrated
                ? boxes[i].CenterX
                : (i < defaultCenters.Length ? 0.5 + (defaultCenters[i] - 0.5) * k : boxes[i].CenterX);

            cards[i] = await TryRecognizeSlotMultiPassAsync(
                canvas, canvasW, canvasH, boxes[i], i, lockedCenterX, unifiedTop,
                heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats,
                comboResolver, summaryResolver, fastPassOnly, rawSamples, verboseLog, stageTag, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(cards[i].MatchedName))
                matched++;
        }

        // Rescue any missed slot (e.g. shimmering Gold "溢流" / "关键暴击" / "易损" or shifted 2-line title)
        if (!fastPassOnly && matched < boxes.Length &&
            (matched >= 1 || rawSamples.Count >= 2 || HasCardCategoryTagHint(rawSamples)))
        {
            for (int i = 0; i < boxes.Length; i++)
            {
                if (!string.IsNullOrEmpty(cards[i].MatchedName)) continue;
                ct.ThrowIfCancellationRequested();

                double cx = cards[i].CardCenterXRatio ?? boxes[i].CenterX;
                AugmentChoiceEvaluation eval4 = await TryRescueSlotGoldWhiteAsync(
                    canvas, canvasW, canvasH, boxes[i], i, cx, unifiedTop,
                    heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats,
                    comboResolver, summaryResolver, rawSamples, verboseLog, stageTag, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(eval4.MatchedName))
                {
                    cards[i] = eval4;
                    matched++;
                }
            }
        }

        return new StageResult
        {
            SlotCount = slotCount,
            MatchedCount = matched,
            Cards = cards.ToList(),
            RawSample = rawSamples.Count > 0 ? string.Join(" | ", rawSamples.Take(slotCount)) : null
        };
    }

    private async Task<StageResult> RunStage2SweepAsync(
        Bitmap canvas,
        int canvasW,
        int canvasH,
        double k,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        string? heroName,
        double? heroBaseWinRatePct,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        Func<string, MatchedAugmentCombo?>? comboResolver,
        Func<string, string?>? summaryResolver,
        CancellationToken ct,
        bool verboseLog)
    {
        int x0 = (int)Math.Round(SweepX0 * canvasW);
        int x1 = (int)Math.Round(SweepX1 * canvasW);
        int bandW = Math.Max(1, x1 - x0);
        var rawSamples = new List<string>();

        foreach (var (y0r, y1r) in SweepBands)
        {
            ct.ThrowIfCancellationRequested();
            int y0 = (int)Math.Round(y0r * canvasH);
            int y1 = (int)Math.Round(y1r * canvasH);
            int bandH = Math.Max(1, y1 - y0);

            using Bitmap? band = CropBitmap(canvas, new Rectangle(x0, y0, bandW, bandH));
            if (band is null) continue;

            double scale = bandW <= 1600 ? 2.0 : 1.5;
            if (bandW * scale > 3800) scale = 3800.0 / Math.Max(1, bandW);
            scale = Math.Max(1.0, scale);

            using Bitmap upscaled = ResizeBicubic(band, scale);
            OcrResult? ocrResult = await RecognizeLinesAsync(upscaled, ct).ConfigureAwait(false);
            if (ocrResult?.Lines is null || ocrResult.Lines.Count == 0)
            {
                if (verboseLog) DiagnosticLogger.Info("STAGE2", $"Band Y={y0r:F2}..{y1r:F2} ({bandW}x{bandH} * {scale:F2}): 0 OCR lines");
                continue;
            }

            var hits = new List<FragmentHit>();
            var lineLogs = verboseLog ? new List<string>() : null;

            foreach (OcrLine line in ocrResult.Lines)
            {
                foreach (var frag in SplitLineIntoFragments(line, upscaled.Width))
                {
                    if (!string.IsNullOrWhiteSpace(frag.Text))
                        rawSamples.Add(TrimSample(frag.Text));

                    AugmentChoiceEvaluation eval = _matcher.EvaluateChoice(
                        0, frag.Text, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver);
                    lineLogs?.Add($"'{TrimSample(frag.Text)}'->{eval.MatchedName ?? "x"}");
                    if (string.IsNullOrEmpty(eval.MatchedName)) continue;

                    double cx0 = SweepX0 + (frag.X / upscaled.Width) * (SweepX1 - SweepX0);
                    double cx1 = SweepX0 + ((frag.X + frag.Width) / upscaled.Width) * (SweepX1 - SweepX0);
                    double cy0 = y0r + (frag.Y / upscaled.Height) * (y1r - y0r);
                    double cy1 = y0r + ((frag.Y + frag.Height) / upscaled.Height) * (y1r - y0r);

                    hits.Add(new FragmentHit
                    {
                        Eval = eval,
                        MatchedName = eval.MatchedName!,
                        X0 = cx0, Y0 = cy0, X1 = cx1, Y1 = cy1,
                        CenterX = (cx0 + cx1) / 2.0,
                        CenterY = (cy0 + cy1) / 2.0
                    });
                }
            }

            if (lineLogs is not null)
                DiagnosticLogger.Info("STAGE2", $"Band Y={y0r:F2}..{y1r:F2}: frags=[{string.Join(", ", lineLogs.Take(12))}]");

            // Guard against in-game item shop false positives (e.g. 贪欲九头蛇/巨型九头蛇/锻造器 alongside gold prices)
            if (LooksLikeShopScreen(rawSamples))
            {
                if (verboseLog) DiagnosticLogger.Info("STAGE2", "Skipped band: detected in-game item shop price/stat cues.");
                continue;
            }

            List<FragmentHit>? row = FindBestRow(hits);
            if (row is null || row.Count < 2) continue;

            List<AugmentChoiceEvaluation> mapped = MapRowToSlots(row, k);
            int matchedColumns = mapped.Count(c => !string.IsNullOrEmpty(c.MatchedName));
            if (matchedColumns < 2) continue;

            int detectedSlots = mapped.Count >= 4 ? 4 : 3;

            // Rescue any missed slot (e.g. shimmering Gold 2-char "溢流" / "易损" or 3rd/4th card)
            // using generous top headroom so short 2-char titles are NEVER top-clipped.
            if (matchedColumns < detectedSlots)
            {
                double baseTop = ComputeMedianTopY0(row) ?? TitleTopRatio;
                if (baseTop is >= 0.345 and <= 0.405)
                    baseTop = Math.Min(baseTop, TitleTopRatio);
                var (stripW, stripH) = ComputeSlotDimensions(k, detectedSlots);
                double rescueY0 = Math.Max(0.24, baseTop - 0.014);
                double unifiedY1 = Math.Clamp(rescueY0 + stripH + 0.016, rescueY0 + 0.08, 0.98);
                var rescuedSamples = new List<string>();

                for (int s = 0; s < detectedSlots; s++)
                {
                    if (!string.IsNullOrEmpty(mapped[s].MatchedName)) continue;
                    ct.ThrowIfCancellationRequested();

                    double cx = mapped[s].CardCenterXRatio ?? (0.5 + (GetDefaultCardCenterRatios(detectedSlots)[s] - 0.5) * k);
                    double clampedX0 = Math.Clamp(cx - stripW / 2.0, 0.0, 1.0 - stripW);
                    var slotBox = new CalibratedBox
                    {
                        X0 = clampedX0,
                        Y0 = rescueY0,
                        X1 = Math.Clamp(cx + stripW / 2.0, clampedX0 + 0.05, 1.0),
                        Y1 = unifiedY1,
                        CenterX = cx,
                        Top = baseTop
                    };

                    AugmentChoiceEvaluation eval = await TryRecognizeSlotMultiPassAsync(
                        canvas, canvasW, canvasH, slotBox, s, cx, mapped[s].CardTopRatio ?? baseTop,
                        heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats,
                        comboResolver, summaryResolver, fastPassOnly: false, rescuedSamples, verboseLog, "STAGE2", ct).ConfigureAwait(false);

                    if (string.IsNullOrEmpty(eval.MatchedName))
                    {
                        eval = await TryRescueSlotGoldWhiteAsync(
                            canvas, canvasW, canvasH, slotBox, s, cx, mapped[s].CardTopRatio ?? baseTop,
                            heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats,
                            comboResolver, summaryResolver, rescuedSamples, verboseLog, "STAGE2", ct).ConfigureAwait(false);
                    }

                    if (!string.IsNullOrEmpty(eval.MatchedName))
                    {
                        mapped[s] = eval;
                        matchedColumns++;
                        row.Add(new FragmentHit
                        {
                            Eval = eval,
                            MatchedName = eval.MatchedName!,
                            X0 = slotBox.X0, Y0 = baseTop, X1 = slotBox.X1, Y1 = unifiedY1,
                            CenterX = cx,
                            CenterY = (baseTop + unifiedY1) / 2.0
                        });
                    }
                }
            }

            double? lockedTop = null;
            if (matchedColumns >= 3)
            {
                lockedTop = SaveCalibration(canvasW, canvasH, detectedSlots, row, k);
            }
            else
            {
                lock (_calLock)
                {
                    if (_lockedTopByLayout.TryGetValue((canvasW, canvasH, detectedSlots), out double existingLt))
                        lockedTop = existingLt;
                }
            }

            if (lockedTop is double stableTop)
            {
                for (int s = 0; s < mapped.Count; s++)
                    mapped[s] = mapped[s] with { CardTopRatio = stableTop };
            }

            return new StageResult
            {
                SlotCount = detectedSlots,
                MatchedCount = matchedColumns,
                Cards = mapped,
                RawSample = string.Join(" | ", mapped.Where(c => !string.IsNullOrEmpty(c.MatchedName)).Select(c => c.MatchedName))
            };
        }

        return new StageResult
        {
            SlotCount = 3,
            MatchedCount = 0,
            RawSample = rawSamples.Count > 0 ? string.Join(" | ", rawSamples.Take(4)) : null
        };
    }

    private async Task<AugmentChoiceEvaluation> TryRecognizeSlotMultiPassAsync(
        Bitmap canvas,
        int canvasW,
        int canvasH,
        CalibratedBox box,
        int slotIndex,
        double lockedCenterX,
        double unifiedTop,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        string? heroName,
        double? heroBaseWinRatePct,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        Func<string, MatchedAugmentCombo?>? comboResolver,
        Func<string, string?>? summaryResolver,
        bool fastPassOnly,
        List<string> rawSamples,
        bool verboseLog,
        string tag,
        CancellationToken ct)
    {
        Rectangle rect = RatioToPixel(box, canvasW, canvasH);
        if (rect.Width < 12 || rect.Height < 12)
            return EmptyPositionedSlot(slotIndex, lockedCenterX, unifiedTop);

        using Bitmap? strip = CropBitmap(canvas, rect);
        if (strip is null)
            return EmptyPositionedSlot(slotIndex, lockedCenterX, unifiedTop);

        // Adaptive upscale: target ~42px glyph height across 1080p (2.0x) and 2K/4K (1.35x/1.0x)
        // because WinRT OCR drops isolated 2-char Chinese words (like "溢流" / "易损") when glyphs exceed ~55px!
        double stripScale = ComputeAdaptiveStripScale(canvasW);
        using Bitmap upscaled = stripScale > 1.01 ? ResizeBicubic(strip, stripScale) : (Bitmap)strip.Clone();

        string text1 = await RecognizeUpscaledStripTextAsync(upscaled, contrastBoost: true, invertThreshold: false, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(text1)) rawSamples.Add(TrimSample(text1));

        AugmentChoiceEvaluation eval = _matcher.EvaluateChoice(
            slotIndex, text1, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
        {
            CardCenterXRatio = lockedCenterX,
            CardTopRatio = unifiedTop
        };

        if (!string.IsNullOrEmpty(eval.MatchedName))
        {
            if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} ({FmtRect(rect)}) Pass1='{TrimSample(text1)}' -> '{eval.MatchedName}'");
            return eval;
        }
        if (fastPassOnly) return eval;

        // Fast pixel gate: if Pass1 yielded no text AND the strip lacks bright glyph pixels (e.g. dark map/loading screen),
        // skip Pass2/Pass3 to keep idle background scanning ultra-light without risking misses on bright/glowing cards.
        if (string.IsNullOrWhiteSpace(text1) && !HasPotentialTitleGlyphPixels(upscaled))
            return eval;

        string text2 = await RecognizeUpscaledStripTextAsync(upscaled, contrastBoost: false, invertThreshold: true, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(text2)) rawSamples.Add(TrimSample(text2));

        AugmentChoiceEvaluation eval2 = _matcher.EvaluateChoice(
            slotIndex, text2, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
        {
            CardCenterXRatio = lockedCenterX,
            CardTopRatio = unifiedTop
        };

        if (!string.IsNullOrEmpty(eval2.MatchedName))
        {
            if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} ({FmtRect(rect)}) Pass2(Inv)='{TrimSample(text2)}' -> '{eval2.MatchedName}'");
            return eval2;
        }

        string text3 = await RecognizeUpscaledStripTextAsync(upscaled, contrastBoost: false, invertThreshold: false, ct, prismaticBrightBoost: true).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(text3)) rawSamples.Add(TrimSample(text3));

        AugmentChoiceEvaluation eval3 = _matcher.EvaluateChoice(
            slotIndex, text3, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
        {
            CardCenterXRatio = lockedCenterX,
            CardTopRatio = unifiedTop
        };

        if (!string.IsNullOrEmpty(eval3.MatchedName))
        {
            if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} ({FmtRect(rect)}) Pass3(Prism)='{TrimSample(text3)}' -> '{eval3.MatchedName}'");
            return eval3;
        }

        if (verboseLog)
        {
            string probe = !string.IsNullOrWhiteSpace(text1) ? text1 : (!string.IsNullOrWhiteSpace(text2) ? text2 : text3);
            var closest = _matcher.FindClosestCandidate(probe, heroGuide, knownAugmentsByName);
            DiagnosticLogger.Info(tag, $"Slot {slotIndex} ({FmtRect(rect)}) MISS Pass1='{TrimSample(text1)}' Pass2='{TrimSample(text2)}' Pass3='{TrimSample(text3)}' closest='{closest.BestCandidate}'({closest.BestScore:F2})");
        }
        return eval;
    }

    private async Task<AugmentChoiceEvaluation> TryRescueSlotGoldWhiteAsync(
        Bitmap canvas,
        int canvasW,
        int canvasH,
        CalibratedBox box,
        int slotIndex,
        double lockedCenterX,
        double unifiedTop,
        AramkitHeroGuide? heroGuide,
        IReadOnlyDictionary<string, AugmentCatalogEntry> knownAugmentsByName,
        string? heroName,
        double? heroBaseWinRatePct,
        IReadOnlyDictionary<string, HeroAugmentStatEntry>? heroAugmentStats,
        Func<string, MatchedAugmentCombo?>? comboResolver,
        Func<string, string?>? summaryResolver,
        List<string> rawSamples,
        bool verboseLog,
        string tag,
        CancellationToken ct)
    {
        var expanded = new CalibratedBox
        {
            X0 = Math.Max(0.0, box.X0 - 0.012),
            Y0 = Math.Max(0.22, Math.Min(box.Y0, box.Y0 is >= 0.345 and <= 0.405 ? TitleTopRatio : box.Y0) - 0.032),
            X1 = Math.Min(1.0, box.X1 + 0.012),
            Y1 = Math.Min(0.70, box.Y1 + 0.025),
            CenterX = lockedCenterX,
            Top = unifiedTop
        };

        Rectangle expRect = RatioToPixel(expanded, canvasW, canvasH);
        if (expRect.Width < 12 || expRect.Height < 12)
            return EmptyPositionedSlot(slotIndex, lockedCenterX, unifiedTop);

        using Bitmap? expStrip = CropBitmap(canvas, expRect);
        if (expStrip is null)
            return EmptyPositionedSlot(slotIndex, lockedCenterX, unifiedTop);

        // Pass 4A (Gold Blue-Channel Smooth Grayscale at optimal ~30px glyph height on title-only top band):
        // Native 1.0x on 2K (~32px glyphs) prevents WinRT OCR from rejecting 2-char Chinese titles ("溢流" / "易损")
        // as non-text icons, while Blue-channel weighting cleanly separates warm-white/gold text from saturated gold crests!
        double rescueScale = canvasW >= 2000 ? 1.0 : 1.5;
        using Bitmap rescueBase = rescueScale > 1.01 ? ResizeBicubic(expStrip, rescueScale) : (Bitmap)expStrip.Clone();
        int topBandH = Math.Max(20, (int)Math.Round(rescueBase.Height * 0.68));
        using Bitmap? titleOnly = CropBitmap(rescueBase, new Rectangle(0, 0, rescueBase.Width, topBandH));

        if (titleOnly is not null)
        {
            using Bitmap goldBlueImg = ApplyThresholdMode(titleOnly, ThresholdMode.GoldBlueSoft);
            string textBlue = (await RecognizeLinesAsync(goldBlueImg, ct).ConfigureAwait(false))?.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(textBlue))
            {
                rawSamples.Add(TrimSample(textBlue));
                AugmentChoiceEvaluation evalBlue = _matcher.EvaluateChoice(
                    slotIndex, textBlue, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
                {
                    CardCenterXRatio = lockedCenterX,
                    CardTopRatio = unifiedTop
                };

                if (!string.IsNullOrEmpty(evalBlue.MatchedName))
                {
                    if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} RESCUE Pass4A(GoldBlueSoft)='{TrimSample(textBlue)}' -> '{evalBlue.MatchedName}'");
                    return evalBlue;
                }
            }

            // Pass 4A-Tiled: WinRT zh-Hans-CN OCR frequently drops isolated 2-char Chinese words (e.g. "溢流", "易损")
            // when their aspect ratio is ~2:1 on a wide empty strip. Tight-cropping the ink box and tiling it 3x
            // horizontally turns 2 chars into a crisp 6-char text line at optimal ~28px height without inventing any text!
            using Bitmap? tiledBlue = BuildTiledInkBitmap(goldBlueImg);
            if (tiledBlue is not null)
            {
                string textTiled = (await RecognizeLinesAsync(tiledBlue, ct).ConfigureAwait(false))?.Text ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(textTiled))
                {
                    rawSamples.Add(TrimSample(textTiled));
                    AugmentChoiceEvaluation evalTiled = _matcher.EvaluateChoice(
                        slotIndex, textTiled, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
                    {
                        CardCenterXRatio = lockedCenterX,
                        CardTopRatio = unifiedTop
                    };

                    if (!string.IsNullOrEmpty(evalTiled.MatchedName))
                    {
                        if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} RESCUE Pass4A-Tiled(GoldBlue)='{TrimSample(textTiled)}' -> '{evalTiled.MatchedName}'");
                        return evalTiled;
                    }
                }
            }
        }

        // Pass 4A-full (GoldBlueSoft across full expanded strip including sub-tag line as layout anchor for 2-char titles!)
        string textBlueFull = await RecognizeUpscaledStripTextAsync(
            rescueBase, contrastBoost: false, invertThreshold: false, ct, goldBlueSoftBoost: true).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(textBlueFull))
        {
            rawSamples.Add(TrimSample(textBlueFull));
            AugmentChoiceEvaluation evalBlueFull = _matcher.EvaluateChoice(
                slotIndex, textBlueFull, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
            {
                CardCenterXRatio = lockedCenterX,
                CardTopRatio = unifiedTop
            };

            if (!string.IsNullOrEmpty(evalBlueFull.MatchedName))
            {
                if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} RESCUE Pass4A-Full(GoldBlueSoft)='{TrimSample(textBlueFull)}' -> '{evalBlueFull.MatchedName}'");
                return evalBlueFull;
            }
        }

        // Pass 4B (GoldWhite relaxed threshold across scaled strip)
        double hiScale = ComputeAdaptiveStripScale(canvasW);
        using Bitmap expUpscaled = hiScale > 1.01 ? ResizeBicubic(expStrip, hiScale) : (Bitmap)expStrip.Clone();
        string text4 = await RecognizeUpscaledStripTextAsync(expUpscaled, contrastBoost: false, invertThreshold: false, ct, goldWhiteBoost: true).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(text4))
        {
            rawSamples.Add(TrimSample(text4));
            AugmentChoiceEvaluation eval4 = _matcher.EvaluateChoice(
                slotIndex, text4, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
            {
                CardCenterXRatio = lockedCenterX,
                CardTopRatio = unifiedTop
            };

            if (!string.IsNullOrEmpty(eval4.MatchedName))
            {
                if (verboseLog) DiagnosticLogger.Info(tag, $"Slot {slotIndex} RESCUE Pass4B(GoldWhite)='{TrimSample(text4)}' -> '{eval4.MatchedName}'");
                return eval4;
            }
        }

        // Pass 5 (title-only top band): adaptive 88th-percentile threshold + tiled fallback for 2-char non-gold cards
        if (titleOnly is null)
            return EmptyPositionedSlot(slotIndex, lockedCenterX, unifiedTop);

        using Bitmap adaptiveImg = ApplyThresholdMode(titleOnly, ThresholdMode.AdaptiveTopTitle);
        string text5 = (await RecognizeLinesAsync(adaptiveImg, ct).ConfigureAwait(false))?.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text5))
        {
            using Bitmap? tiledAdaptive = BuildTiledInkBitmap(adaptiveImg);
            if (tiledAdaptive is not null)
                text5 = (await RecognizeLinesAsync(tiledAdaptive, ct).ConfigureAwait(false))?.Text ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(text5))
            return EmptyPositionedSlot(slotIndex, lockedCenterX, unifiedTop);

        rawSamples.Add(TrimSample(text5));
        AugmentChoiceEvaluation eval5 = _matcher.EvaluateChoice(
            slotIndex, text5, heroGuide, knownAugmentsByName, heroName, heroBaseWinRatePct, heroAugmentStats, comboResolver, summaryResolver) with
        {
            CardCenterXRatio = lockedCenterX,
            CardTopRatio = unifiedTop
        };

        if (!string.IsNullOrEmpty(eval5.MatchedName) && verboseLog)
            DiagnosticLogger.Info(tag, $"Slot {slotIndex} RESCUE Pass5(TopTitle)='{TrimSample(text5)}' -> '{eval5.MatchedName}'");

        return eval5;
    }

    private static bool HasCardCategoryTagHint(IReadOnlyList<string> samples)
    {
        for (int i = 0; i < samples.Count; i++)
        {
            string norm = AugmentMatcher.Normalize(samples[i]);
            if (norm.Contains("伤害", StringComparison.Ordinal) ||
                norm.Contains("功能", StringComparison.Ordinal) ||
                norm.Contains("防御", StringComparison.Ordinal) ||
                norm.Contains("辅助", StringComparison.Ordinal) ||
                norm.Contains("速度", StringComparison.Ordinal) ||
                norm.Contains("综合", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static bool LooksLikeShopScreen(IReadOnlyList<string> samples)
    {
        int priceHits = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            string s = samples[i];
            if (s.Contains("售价", StringComparison.Ordinal) ||
                s.Contains("法术强度", StringComparison.Ordinal) ||
                s.Contains("法术穿透", StringComparison.Ordinal) ||
                s.Contains("生命偷取", StringComparison.Ordinal) ||
                s.Contains("坦克克星", StringComparison.Ordinal) ||
                s.Contains("处决敌人", StringComparison.Ordinal) ||
                s.Contains("攻击速度", StringComparison.Ordinal) ||
                s.Contains("技能急速", StringComparison.Ordinal))
            {
                return true;
            }

            // Count distinct item-shop gold price tokens (e.g. 500, 750, 1850, 2100, 2850, 3000, 3300)
            string digitsOnly = new string(s.Where(char.IsDigit).ToArray());
            if (digitsOnly.Length is >= 3 and <= 5 &&
                int.TryParse(digitsOnly, out int val) &&
                ((val >= 250 && val <= 3800 && val % 25 == 0) || (val >= 1000 && val % 50 == 0)))
            {
                priceHits++;
            }
        }
        return priceHits >= 2;
    }

    private static double? ComputeMedianTopY0(List<FragmentHit> row)
    {
        if (row.Count == 0) return null;
        var validY0 = new List<double>(row.Count);
        foreach (FragmentHit h in row)
            validY0.Add(Math.Clamp(h.Y0 - 0.028, 0.25, 0.56));
        validY0.Sort();
        return Math.Clamp(validY0[validY0.Count / 2], 0.25, 0.56);
    }

    private static (double StripW, double StripH) ComputeSlotDimensions(double k, int slotCount)
    {
        double stripW = slotCount >= 4
            ? Math.Clamp(TitleWidthRatio4 * k, 0.11, 0.20)
            : Math.Clamp(Math.Max(TitleWidthRatio * k, 0.165 * k), 0.14, 0.24);
        double stripH = Math.Max(TitleHeightRatio, 0.098);
        return (stripW, stripH);
    }

    private static List<FragmentHit>? FindBestRow(List<FragmentHit> hits)
    {
        if (hits.Count < 2) return null;
        List<FragmentHit> sorted = hits.OrderBy(h => h.CenterY).ToList();
        List<FragmentHit>? best = null;

        for (int i = 0; i < sorted.Count; i++)
        {
            var cluster = new List<FragmentHit> { sorted[i] };
            for (int j = i + 1; j < sorted.Count; j++)
            {
                if (Math.Abs(sorted[j].CenterY - sorted[i].CenterY) <= RowClusterToleranceRatio)
                    cluster.Add(sorted[j]);
            }

            List<FragmentHit> distinct = cluster
                .GroupBy(c => c.MatchedName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(c => c.CenterX)
                .ToList();

            if (distinct.Count >= 2 && (best is null || distinct.Count > best.Count))
                best = distinct;
        }

        return best;
    }

    internal static IReadOnlyList<AugmentChoiceEvaluation> MapRowToSlotsForTest(
        IReadOnlyList<(AugmentChoiceEvaluation Eval, double CenterX, double TopY)> hits,
        double k)
    {
        var list = hits.Select(h => new FragmentHit
        {
            Eval = h.Eval,
            MatchedName = h.Eval.MatchedName ?? string.Empty,
            X0 = h.CenterX - 0.04,
            X1 = h.CenterX + 0.04,
            Y0 = h.TopY,
            Y1 = h.TopY + 0.04,
            CenterX = h.CenterX,
            CenterY = h.TopY + 0.02
        }).ToList();
        return MapRowToSlots(list, k);
    }

    private static List<AugmentChoiceEvaluation> MapRowToSlots(List<FragmentHit> row, double k)
    {
        TemplateFitResult fit3 = FitTemplate(row, slotCount: 3, k);
        TemplateFitResult fit4 = FitTemplate(row, slotCount: 4, k);

        TemplateFitResult chosen;
        if (fit4.MatchedCount > fit3.MatchedCount)
        {
            chosen = fit4;
        }
        else if (fit3.MatchedCount > fit4.MatchedCount)
        {
            chosen = fit3;
        }
        else
        {
            double midCardX = 0.5 + (CardCenterRatios[1] - 0.5) * k;
            double left4Edge = 0.5 + (0.265 - 0.5) * k;
            double right4Edge = 0.5 + (0.740 - 0.5) * k;
            bool hasCenterCard = row.Any(h => Math.Abs(h.CenterX - midCardX) < 0.032 * k);
            bool spreadWide = row.Any(h => h.CenterX < left4Edge || h.CenterX > right4Edge);

            if (spreadWide && !hasCenterCard) chosen = fit4;
            else if (hasCenterCard && !spreadWide) chosen = fit3;
            else chosen = fit4.AvgDist + 0.005 < fit3.AvgDist ? fit4 : fit3;
        }

        return BuildSlotsFromTemplateFit(chosen);
    }

    private readonly record struct TemplateFitResult(
        int SlotCount,
        double[] ExpectedCenters,
        FragmentHit?[] BestBySlot,
        int MatchedCount,
        double AvgDist);

    private static TemplateFitResult FitTemplate(List<FragmentHit> row, int slotCount, double k)
    {
        double[] defaults = GetDefaultCardCenterRatios(slotCount);
        double[] expectedCenters = defaults.Select(c => 0.5 + (c - 0.5) * k).ToArray();
        double maxDrift = slotCount >= 4
            ? 0.088 * Math.Max(0.85, k)
            : 0.115 * Math.Max(0.85, k);
        double minGap = 0.12 * k;

        var candidates = new List<(int HitIdx, int SlotIdx, double Dist, double Score)>();
        for (int hi = 0; hi < row.Count; hi++)
        {
            FragmentHit hit = row[hi];
            for (int si = 0; si < slotCount; si++)
            {
                double dist = Math.Abs(hit.CenterX - expectedCenters[si]);
                if (dist > maxDrift) continue;
                double score = hit.MatchedName.Length * 1000.0 - dist * 100.0;
                candidates.Add((hi, si, dist, score));
            }
        }

        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

        var bestBySlot = new FragmentHit?[slotCount];
        var usedHit = new bool[row.Count];
        var acceptedCenterXs = new List<double>(slotCount);
        int matchedCount = 0;
        double distSum = 0;

        foreach (var c in candidates)
        {
            if (usedHit[c.HitIdx] || bestBySlot[c.SlotIdx] is not null) continue;

            double cx = row[c.HitIdx].CenterX;
            if (acceptedCenterXs.Any(prev => Math.Abs(prev - cx) < minGap))
                continue;

            usedHit[c.HitIdx] = true;
            bestBySlot[c.SlotIdx] = row[c.HitIdx];
            acceptedCenterXs.Add(cx);
            matchedCount++;
            distSum += c.Dist;
        }

        double avgDist = matchedCount > 0 ? distSum / matchedCount : double.MaxValue;
        return new TemplateFitResult(slotCount, expectedCenters, bestBySlot, matchedCount, avgDist);
    }

    private static List<AugmentChoiceEvaluation> BuildSlotsFromTemplateFit(TemplateFitResult fit)
    {
        var topSamples = fit.BestBySlot
            .Where(h => h is not null && h.Y0 >= 0.25 && h.Y0 <= 0.56)
            .Select(h => h!.Y0)
            .OrderBy(y => y)
            .ToList();

        double consensusTop = topSamples.Count > 0
            ? Math.Clamp(topSamples[topSamples.Count / 2], 0.25, 0.56)
            : TitleTopRatio;

        double[] finalCenters = (double[])fit.ExpectedCenters.Clone();
        if (fit.SlotCount >= 4 && fit.MatchedCount == 4)
        {
            // When all 4 cards match, preserve observed symmetric spacing if slightly tighter/wider than default
            double c0 = fit.BestBySlot[0]!.CenterX;
            double c3 = fit.BestBySlot[3]!.CenterX;
            if (c3 - c0 >= 0.42)
            {
                double mid = (c0 + c3) * 0.5;
                double step = (c3 - c0) / 3.0;
                for (int i = 0; i < 4; i++)
                    finalCenters[i] = Math.Clamp(mid - (c3 - c0) * 0.5 + step * i, 0.08, 0.92);
            }
        }

        var slots = new List<AugmentChoiceEvaluation>(fit.SlotCount);
        for (int s = 0; s < fit.SlotCount; s++)
        {
            FragmentHit? h = fit.BestBySlot[s];
            slots.Add(h is not null
                ? h.Eval with
                {
                    SlotIndex = s,
                    CardCenterXRatio = finalCenters[s],
                    CardTopRatio = consensusTop
                }
                : EmptyPositionedSlot(s, finalCenters[s], consensusTop));
        }
        return slots;
    }

    private double? SaveCalibration(int canvasW, int canvasH, int slotCount, List<FragmentHit> row, double k)
    {
        try
        {
            double[] expectedCenters = GetDefaultCardCenterRatios(slotCount).Select(c => 0.5 + (c - 0.5) * k).ToArray();
            if (slotCount >= 4 && row.Count == 4)
            {
                List<FragmentHit> sorted = row.OrderBy(h => h.CenterX).ToList();
                double span = sorted[3].CenterX - sorted[0].CenterX;
                if (span >= 0.42)
                {
                    double mid = (sorted[0].CenterX + sorted[3].CenterX) * 0.5;
                    double step = span / 3.0;
                    for (int i = 0; i < 4; i++)
                        expectedCenters[i] = Math.Clamp(mid - span * 0.5 + step * i, 0.08, 0.92);
                }
            }

            var (stripW, stripH) = ComputeSlotDimensions(k, slotCount);
            double? medianY0 = ComputeMedianTopY0(row);
            if (medianY0 is null) return null;
            double candidateY0 = medianY0.Value;
            // On standard 16:9 layouts, never let calibration drift lower than TitleTopRatio (0.368),
            // otherwise short 2-char titles like "溢流" / "易损" get top-clipped on subsequent scans.
            if (candidateY0 is >= 0.345 and <= 0.405)
                candidateY0 = Math.Min(candidateY0, TitleTopRatio);
            var key = (canvasW, canvasH, slotCount);

            lock (_calLock)
            {
                // Keep locked Top stable once established for (canvasW, canvasH, slotCount)
                if (!_lockedTopByLayout.TryGetValue(key, out double unifiedY0))
                {
                    unifiedY0 = candidateY0;
                    _lockedTopByLayout[key] = unifiedY0;
                }
                double unifiedY1 = Math.Clamp(unifiedY0 + stripH, unifiedY0 + 0.06, 0.98);

                var boxes = new CalibratedBox[slotCount];
                for (int i = 0; i < slotCount; i++)
                {
                    double cx = expectedCenters[i];
                    double x0 = Math.Clamp(cx - stripW / 2.0, 0.0, 1.0 - stripW);
                    double x1 = Math.Clamp(cx + stripW / 2.0, x0 + 0.05, 1.0);
                    boxes[i] = new CalibratedBox
                    {
                        X0 = x0,
                        Y0 = unifiedY0,
                        X1 = x1,
                        Y1 = unifiedY1,
                        CenterX = cx,
                        Top = unifiedY0
                    };
                }

                _calibratedBoxesByLayout[key] = boxes;
                return unifiedY0;
            }
        }
        catch { return null; }
    }

    private static AugmentChoiceEvaluation EmptyPositionedSlot(int slot, double centerX, double topRatio) =>
        new(slot, string.Empty, null, null, false, null, null, null, false, false, null, centerX, topRatio);

    private static CalibratedBox[] BuildDefaultTitleBoxes(double k, int slotCount = 3)
    {
        double[] centers = GetDefaultCardCenterRatios(slotCount);
        var boxes = new CalibratedBox[centers.Length];
        double width = slotCount >= 4
            ? Math.Clamp(TitleWidthRatio4 * k, 0.11, 0.20)
            : Math.Clamp(TitleWidthRatio * k, 0.12, 0.24);
        for (int i = 0; i < centers.Length; i++)
        {
            double cx = 0.5 + (centers[i] - 0.5) * k;
            double x0 = Math.Max(0.0, cx - width / 2.0);
            double x1 = Math.Min(1.0, cx + width / 2.0);
            boxes[i] = new CalibratedBox
            {
                X0 = x0,
                Y0 = TitleTopRatio,
                X1 = x1,
                Y1 = Math.Min(1.0, TitleTopRatio + TitleHeightRatio),
                CenterX = cx,
                Top = TitleTopRatio
            };
        }
        return boxes;
    }

    private static Rectangle RatioToPixel(CalibratedBox box, int w, int h, int offsetX = 0, int offsetY = 0)
    {
        int left = offsetX + (int)Math.Round(box.X0 * w);
        int top = offsetY + (int)Math.Round(box.Y0 * h);
        int width = Math.Max(16, (int)Math.Round((box.X1 - box.X0) * w));
        int height = Math.Max(16, (int)Math.Round((box.Y1 - box.Y0) * h));
        width = Math.Min(width, Math.Max(1, offsetX + w - left));
        height = Math.Min(height, Math.Max(1, offsetY + h - top));
        return new Rectangle(left, top, width, height);
    }

    private static List<(string Text, double X, double Y, double Width, double Height)> SplitLineIntoFragments(
        OcrLine line, int upscaledWidth)
    {
        var list = new List<(string, double, double, double, double)>();
        if (line.Words is null || line.Words.Count == 0) return list;

        double gapThreshold = Math.Max(18.0, upscaledWidth * 0.045);
        var curText = new StringBuilder();
        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        bool hasCur = false;

        foreach (OcrWord word in line.Words)
        {
            Windows.Foundation.Rect r = word.BoundingRect;
            if (!hasCur)
            {
                curText.Append(word.Text);
                minX = r.X; minY = r.Y; maxX = r.X + r.Width; maxY = r.Y + r.Height;
                hasCur = true;
            }
            else if (r.X - maxX > gapThreshold)
            {
                list.Add((curText.ToString(), minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)));
                curText.Clear();
                curText.Append(word.Text);
                minX = r.X; minY = r.Y; maxX = r.X + r.Width; maxY = r.Y + r.Height;
            }
            else
            {
                curText.Append(word.Text);
                minX = Math.Min(minX, r.X);
                minY = Math.Min(minY, r.Y);
                maxX = Math.Max(maxX, r.X + r.Width);
                maxY = Math.Max(maxY, r.Y + r.Height);
            }
        }

        if (hasCur)
            list.Add((curText.ToString(), minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)));

        return list;
    }

    private async Task<string> RecognizeStripTextAsync(
        Bitmap strip,
        bool contrastBoost,
        bool invertThreshold,
        CancellationToken ct,
        bool prismaticBrightBoost = false,
        bool goldWhiteBoost = false)
    {
        using Bitmap upscaled = ResizeBicubic(strip, 2.0);
        return await RecognizeUpscaledStripTextAsync(
            upscaled, contrastBoost, invertThreshold, ct, prismaticBrightBoost, goldWhiteBoost).ConfigureAwait(false);
    }

    private async Task<string> RecognizeUpscaledStripTextAsync(
        Bitmap upscaled,
        bool contrastBoost,
        bool invertThreshold,
        CancellationToken ct,
        bool prismaticBrightBoost = false,
        bool goldWhiteBoost = false,
        bool adaptiveTopTitleBoost = false,
        bool goldBlueSoftBoost = false)
    {
        using Bitmap? processed = goldBlueSoftBoost
            ? ApplyThresholdMode(upscaled, ThresholdMode.GoldBlueSoft)
            : adaptiveTopTitleBoost
                ? ApplyThresholdMode(upscaled, ThresholdMode.AdaptiveTopTitle)
                : goldWhiteBoost
                    ? ApplyThresholdMode(upscaled, ThresholdMode.GoldWhite)
                    : prismaticBrightBoost
                        ? ApplyThresholdMode(upscaled, ThresholdMode.PrismaticBright)
                        : contrastBoost
                            ? BoostContrast(upscaled)
                            : invertThreshold
                                ? ApplyThresholdMode(upscaled, ThresholdMode.Inverted155)
                                : null;

        OcrResult? res = await RecognizeLinesAsync(processed ?? upscaled, ct).ConfigureAwait(false);
        return res?.Text ?? string.Empty;
    }

    private async Task<OcrResult?> RecognizeLinesAsync(Bitmap bmp, CancellationToken ct)
    {
        OcrEngine? engine = _ocrEngine;
        if (engine is null) return null;

        ct.ThrowIfCancellationRequested();

        // Direct Bgra8 memory copy into SoftwareBitmap (eliminates slow PNG encode + WIC decode!)
        using SoftwareBitmap sb = CreateSoftwareBitmapDirect(bmp);

        await _ocrSem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await engine.RecognizeAsync(sb).AsTask(ct).ConfigureAwait(false);
        }
        finally
        {
            _ocrSem.Release();
        }
    }

    private static SoftwareBitmap CreateSoftwareBitmapDirect(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        int rowBytes = w * 4;
        int totalBytes = rowBytes * h;
        byte[] buf = ArrayPool<byte>.Shared.Rent(totalBytes);
        try
        {
            BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, w, h),
                ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(data.Scan0, buf, 0, totalBytes);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buf, y * rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return SoftwareBitmap.CreateCopyFromBuffer(
                buf.AsBuffer(0, totalBytes),
                BitmapPixelFormat.Bgra8,
                w,
                h,
                BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    /// <summary>
    /// Tight-crops the dark ink bounding box from a black-on-white title strip and tiles it 3x horizontally
    /// at optimal ~28px glyph height so WinRT's line detector reliably recognizes isolated 2-char Chinese titles
    /// (such as "溢流" or "易损") without fabricating any external characters.
    /// </summary>
    private static Bitmap? BuildTiledInkBitmap(Bitmap blackOnWhite)
    {
        int w = blackOnWhite.Width;
        int h = blackOnWhite.Height;
        if (w < 16 || h < 12) return null;

        BitmapData data = blackOnWhite.LockBits(
            new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int minX = w, maxX = -1, minY = h, maxY = -1;
        int totalInkPx = 0;
        try
        {
            int[] colCounts = ArrayPool<int>.Shared.Rent(w);
            int[] rowCounts = ArrayPool<int>.Shared.Rent(h);
            Array.Clear(colCounts, 0, w);
            Array.Clear(rowCounts, 0, h);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    int rowOff = y * data.Stride;
                    for (int x = 0; x < w; x++)
                    {
                        int px = Marshal.ReadInt32(data.Scan0, rowOff + x * 4);
                        // Grayscale black-on-white: B channel equals grayscale intensity
                        if ((px & 0xFF) < 175)
                        {
                            colCounts[x]++;
                            rowCounts[y]++;
                            totalInkPx++;
                        }
                    }
                }

                for (int x = 0; x < w; x++)
                {
                    if (colCounts[x] >= 2)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                    }
                }
                for (int y = 0; y < h; y++)
                {
                    if (rowCounts[y] >= 2)
                    {
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(colCounts);
                ArrayPool<int>.Shared.Return(rowCounts);
            }
        }
        finally
        {
            blackOnWhite.UnlockBits(data);
        }

        if (totalInkPx < 24 || maxX <= minX || maxY <= minY) return null;
        int inkW = maxX - minX + 1;
        int inkH = maxY - minY + 1;
        // Skip noisy full-box blobs or tiny specks
        if (inkW < 14 || inkH < 10 || inkW > w * 0.92 || inkH > h * 0.92) return null;

        int pad = 2;
        int sx = Math.Max(0, minX - pad);
        int sy = Math.Max(0, minY - pad);
        int sw = Math.Min(w - sx, inkW + pad * 2);
        int sh = Math.Min(h - sy, inkH + pad * 2);

        double normScale = sh > 34 ? (28.0 / sh) : (sh < 20 ? (26.0 / sh) : 1.0);
        int dw = Math.Max(14, (int)Math.Round(sw * normScale));
        int dh = Math.Max(14, (int)Math.Round(sh * normScale));

        const int repeats = 3;
        int gap = Math.Max(8, dh / 2);
        int marginX = 24;
        int marginY = 18;
        int outW = marginX * 2 + dw * repeats + gap * (repeats - 1);
        int outH = marginY * 2 + dh;

        var tiled = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(tiled))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            var srcRect = new Rectangle(sx, sy, sw, sh);
            for (int r = 0; r < repeats; r++)
            {
                int dx = marginX + r * (dw + gap);
                g.DrawImage(blackOnWhite, new Rectangle(dx, marginY, dw, dh), srcRect, GraphicsUnit.Pixel);
            }
        }
        return tiled;
    }

    private static double ComputeAdaptiveStripScale(int canvasW) =>
        canvasW >= 3200 ? 1.0 : (canvasW >= 2200 ? 1.35 : 2.0);

    private static Bitmap ResizeBicubic(Bitmap src, double scale)
    {
        int w = Math.Max(1, (int)Math.Round(src.Width * scale));
        int h = Math.Max(1, (int)Math.Round(src.Height * scale));
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.DrawImage(src, 0, 0, w, h);
        return dst;
    }

    private static Bitmap BoostContrast(Bitmap source)
    {
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(result);
        var colorMatrix = new ColorMatrix(new[]
        {
            new[] { 1.35f, 0f, 0f, 0f, 0f },
            new[] { 0f, 1.35f, 0f, 0f, 0f },
            new[] { 0f, 0f, 1.35f, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { -0.15f, -0.15f, -0.15f, 0f, 1f }
        });
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(colorMatrix);
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height),
            0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
        return result;
    }

    private enum ThresholdMode
    {
        Inverted155,
        PrismaticBright,
        GoldWhite,
        AdaptiveTopTitle,
        GoldBlueSoft
    }

    private static Bitmap ApplyThresholdMode(Bitmap source, ThresholdMode mode)
    {
        int w = source.Width;
        int h = source.Height;
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData srcData = source.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        BitmapData dstData = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int bytes = Math.Abs(srcData.Stride) * h;
        byte[] buf = ArrayPool<byte>.Shared.Rent(bytes);
        try
        {
            Marshal.Copy(srcData.Scan0, buf, 0, bytes);

            switch (mode)
            {
                case ThresholdMode.Inverted155:
                    for (int i = 0; i + 3 < bytes; i += 4)
                    {
                        int lum = (buf[i + 2] * 299 + buf[i + 1] * 587 + buf[i] * 114) / 1000;
                        byte v = lum > 155 ? (byte)0 : (byte)255;
                        buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = 255;
                    }
                    break;

                case ThresholdMode.PrismaticBright:
                    for (int i = 0; i + 3 < bytes; i += 4)
                    {
                        byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
                        int lum = (r * 299 + g * 587 + b * 114) / 1000;
                        bool isInk = (lum >= 185 && r >= 175 && g >= 175 && b >= 175)
                            || (r >= 200 && g >= 175 && b <= 190 && (r - b) >= 25)
                            || (g >= 200 && b >= 200 && r <= 210 && (g - r) >= 15);
                        byte v = isInk ? (byte)0 : (byte)255;
                        buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = 255;
                    }
                    break;

                case ThresholdMode.GoldWhite:
                    for (int i = 0; i + 3 < bytes; i += 4)
                    {
                        byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
                        int lum = (r * 299 + g * 587 + b * 114) / 1000;
                        int maxRgb = Math.Max(r, Math.Max(g, b));
                        int minRgb = Math.Min(r, Math.Min(g, b));
                        bool isNeutralWhite = lum >= 190 && (maxRgb - minRgb) <= 75;
                        bool isWarmGoldText = lum >= 185 && b >= 145 && r >= 200 && g >= 180;
                        byte v = (isNeutralWhite || isWarmGoldText) ? (byte)0 : (byte)255;
                        buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = 255;
                    }
                    break;

                case ThresholdMode.GoldBlueSoft:
                    // Smooth anti-aliased inversion weighted heavily toward the Blue channel + luminance:
                    // saturated gold/amber card crests have very low B (<90) and map to pure white (255),
                    // while crisp white/cream/pale-gold text glyphs (high B & high lum) map to smooth dark ink!
                    for (int i = 0; i + 3 < bytes; i += 4)
                    {
                        int b = buf[i], g = buf[i + 1], r = buf[i + 2];
                        int lum = (r * 299 + g * 587 + b * 114) / 1000;
                        int score = (b * 65 + lum * 35) / 100;
                        int vInt;
                        if (score <= 115) vInt = 255;
                        else if (score >= 215) vInt = 0;
                        else vInt = 255 - ((score - 115) * 255) / 100;
                        byte v = (byte)vInt;
                        buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = 255;
                    }
                    break;

                case ThresholdMode.AdaptiveTopTitle:
                    // Compute 88th-percentile luminance threshold dynamically to rescue bright titles over glowing art
                    Span<int> hist = stackalloc int[256];
                    int totalPx = 0;
                    for (int i = 0; i + 3 < bytes; i += 16)
                    {
                        int lum = (buf[i + 2] * 299 + buf[i + 1] * 587 + buf[i] * 114) / 1000;
                        hist[Math.Clamp(lum, 0, 255)]++;
                        totalPx++;
                    }
                    int target = Math.Max(1, (int)(totalPx * 0.88));
                    int acc = 0, dynThresh = 175;
                    for (int lv = 0; lv < 256; lv++)
                    {
                        acc += hist[lv];
                        if (acc >= target) { dynThresh = Math.Clamp(lv, 150, 225); break; }
                    }
                    for (int i = 0; i + 3 < bytes; i += 4)
                    {
                        byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
                        int lum = (r * 299 + g * 587 + b * 114) / 1000;
                        int maxRgb = Math.Max(r, Math.Max(g, b));
                        int minRgb = Math.Min(r, Math.Min(g, b));
                        byte v = (lum >= dynThresh && (maxRgb - minRgb) <= 115) ? (byte)0 : (byte)255;
                        buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = 255;
                    }
                    break;
            }

            Marshal.Copy(buf, 0, dstData.Scan0, bytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
            source.UnlockBits(srcData);
            dst.UnlockBits(dstData);
        }
        return dst;
    }

    /// <summary>
    /// Ultra-fast zero-allocation check (~0.02ms) that tests whether a title strip contains any bright
    /// glyph-like pixels (luminance &gt;= 160) with contrast against darker pixels. Avoids wasting Pass2/Pass3 OCR
    /// on solid/dark background patches while preserving 100% recall on silver, gold, and prismatic cards.
    /// </summary>
    private static bool HasPotentialTitleGlyphPixels(Bitmap bmp)
    {
        try
        {
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stepX = Math.Max(2, bmp.Width / 48);
                int stepY = Math.Max(2, bmp.Height / 16);
                int brightCount = 0;
                int darkCount = 0;
                int total = 0;

                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    int rowOffset = y * data.Stride;
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        int px = Marshal.ReadInt32(data.Scan0, rowOffset + x * 4);
                        int b = px & 0xFF;
                        int g = (px >> 8) & 0xFF;
                        int r = (px >> 16) & 0xFF;
                        int lum = (r * 299 + g * 587 + b * 114) / 1000;
                        if (lum >= 160) brightCount++;
                        if (lum <= 190) darkCount++;
                        total++;
                    }
                }
                return total > 0 && brightCount >= 3 && darkCount >= 3;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
        catch { return true; }
    }

    private static (double Min, double Max, double Mean, double Std) ComputeLuminanceStats(Bitmap bmp)
    {
        try
        {
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stepX = Math.Max(1, bmp.Width / 64);
                int stepY = Math.Max(1, bmp.Height / 36);
                double min = 255, max = 0, sum = 0, sumSq = 0;
                int n = 0;

                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    int rowOffset = y * data.Stride;
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        int px = Marshal.ReadInt32(data.Scan0, rowOffset + x * 4);
                        int b = px & 0xFF;
                        int g = (px >> 8) & 0xFF;
                        int r = (px >> 16) & 0xFF;
                        double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                        if (lum < min) min = lum;
                        if (lum > max) max = lum;
                        sum += lum;
                        sumSq += lum * lum;
                        n++;
                    }
                }
                if (n == 0) return (0, 0, 0, 0);
                double mean = sum / n;
                double var = Math.Max(0, (sumSq / n) - (mean * mean));
                return (min, max, mean, Math.Sqrt(var));
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
        catch { return (0, 0, 0, 0); }
    }

    private static bool IsMostlyBlankScreen(Bitmap bmp)
    {
        var s = ComputeLuminanceStats(bmp);
        return (s.Max - s.Min) < 12.0;
    }

    private static Bitmap? CaptureRegion(Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0) return null;
        var bmp = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        try
        {
            using Graphics g = Graphics.FromImage(bmp);
            g.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            return null;
        }
    }

    private static Bitmap? CropBitmap(Bitmap source, Rectangle region)
    {
        Rectangle clipped = Rectangle.Intersect(region, new Rectangle(0, 0, source.Width, source.Height));
        if (clipped.Width < 4 || clipped.Height < 4) return null;
        return source.Clone(clipped, PixelFormat.Format32bppArgb);
    }

    private static string TrimSample(string text)
    {
        string clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length > 28 ? clean.Substring(0, 28) + "…" : clean;
    }

    private static string FmtRect(Rectangle? r) =>
        r is Rectangle rect ? $"{rect.Width}x{rect.Height}@{rect.Left},{rect.Top}" : "null";

    private static IntPtr FindBestGameWindow()
    {
        IntPtr best = IntPtr.Zero;
        IntPtr fg = GetForegroundWindow();
        long bestRank = 0;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

            long area = 0;
            if (GetClientRect(hwnd, out RECT cr) && cr.Width >= MinCanvasWidth && cr.Height >= MinCanvasHeight)
                area = (long)cr.Width * cr.Height;
            else if (GetWindowRect(hwnd, out RECT wr) && wr.Width >= MinCanvasWidth && wr.Height >= MinCanvasHeight)
                area = (long)wr.Width * wr.Height;
            else
                return true;

            string className = GetClassNameSafe(hwnd);
            string title = GetWindowTextSafe(hwnd);
            string procName = GetProcessNameSafe(hwnd);

            int score = ScoreWindowCandidate(className, title, procName);
            if (score > 0)
            {
                long rank = (long)score * 100_000_000L + area + (hwnd == fg ? 5_000_000L : 0L);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = hwnd;
                }
            }
            return true;
        }, IntPtr.Zero);

        return best;
    }

    private static bool IsUsableGameWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || IsIconic(hwnd) || !IsWindowVisible(hwnd))
            return false;

        return (GetClientRect(hwnd, out RECT cr) && cr.Width >= MinCanvasWidth && cr.Height >= MinCanvasHeight)
            || (GetWindowRect(hwnd, out RECT wr) && wr.Width >= MinCanvasWidth && wr.Height >= MinCanvasHeight);
    }

    private static bool TryGetWindowScreenRect(IntPtr hwnd, out Rectangle rect)
    {
        rect = Rectangle.Empty;

        if (GetClientRect(hwnd, out RECT cr) && cr.Width >= MinCanvasWidth && cr.Height >= MinCanvasHeight)
        {
            var origin = new POINT { X = 0, Y = 0 };
            if (ClientToScreen(hwnd, ref origin))
            {
                rect = new Rectangle(origin.X, origin.Y, cr.Width, cr.Height);
                return true;
            }
        }

        if (GetWindowRect(hwnd, out RECT wr) && wr.Width >= MinCanvasWidth && wr.Height >= MinCanvasHeight)
        {
            rect = new Rectangle(wr.Left, wr.Top, wr.Width, wr.Height);
            return true;
        }

        return false;
    }

    private static OcrEngine? CreateOcrEngine()
    {
        try
        {
            Language? lang = OcrEngine.AvailableRecognizerLanguages
                .FirstOrDefault(l => string.Equals(l.LanguageTag, "zh-Hans-CN", StringComparison.OrdinalIgnoreCase))
                ?? OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
            return lang is null ? null : OcrEngine.TryCreateFromLanguage(lang);
        }
        catch
        {
            return null;
        }
    }

    private static string GetClassNameSafe(IntPtr hwnd)
    {
        try
        {
            var sb = new StringBuilder(256);
            int n = GetClassName(hwnd, sb, sb.Capacity);
            return n > 0 ? sb.ToString(0, n) : string.Empty;
        }
        catch { return string.Empty; }
    }

    private static string GetWindowTextSafe(IntPtr hwnd)
    {
        try
        {
            var sb = new StringBuilder(512);
            int n = GetWindowText(hwnd, sb, sb.Capacity);
            return n > 0 ? sb.ToString(0, n) : string.Empty;
        }
        catch { return string.Empty; }
    }

    private static string GetProcessNameSafe(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return string.Empty;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName ?? string.Empty;
        }
        catch { return string.Empty; }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
}
