using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using HexGem.Models;
using HexGem.Services;

namespace HexGem;

public partial class App : System.Windows.Application
{
    [DllImport("user32.dll")]
    private static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int value);

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showMainEvent;
    private ManualResetEventSlim? _exitSignal;
    private bool _isCliMode;
    private int _exitCleanupDone;

    internal bool IsDesktopMainSession { get; private set; }
    internal static bool DisableStartupForTests { get; set; }

    static App()
    {
        try
        {
            System.Net.ServicePointManager.DefaultConnectionLimit = 32;
            // Force PerMonitorV2 physical pixel awareness before WPF or WinForms initializes
            if (SetProcessDpiAwarenessContext(new IntPtr(-4)) == IntPtr.Zero)
                _ = SetProcessDpiAwareness(2);
        }
        catch { }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (DisableStartupForTests)
        {
            IsDesktopMainSession = false;
            return;
        }
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--sync-bundle", StringComparison.OrdinalIgnoreCase))
        {
            _isCliMode = true;
            string outPath = e.Args[1];
            try
            {
                await SyncBundleAsync(outPath);
                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        const string mutexName = @"Local\HexGem_SingleInstance_v1";
        const string eventName = @"Local\HexGem_ShowMain_v1";
        bool createdNew = false;
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, mutexName, out createdNew);
            if (!createdNew)
            {
                try
                {
                    using var existingSignal = EventWaitHandle.OpenExisting(eventName);
                    existingSignal.Set();
                }
                catch { }
                Shutdown(0);
                Environment.Exit(0);
                return;
            }

            _showMainEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            _exitSignal = new ManualResetEventSlim(false);
            StartExternalWakeListener(_showMainEvent, _exitSignal);
        }
        catch { }

        IsDesktopMainSession = true;
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void StartExternalWakeListener(EventWaitHandle showEvent, ManualResetEventSlim exitSignal)
    {
        var t = new Thread(() =>
        {
            WaitHandle[] handles = { showEvent, exitSignal.WaitHandle };
            while (true)
            {
                try
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx != 0) break;
                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (MainWindow is MainWindow mw)
                                mw.ShowMainFromExternalSignal();
                        }));
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                }
            }
        })
        {
            IsBackground = true,
            Name = "HaidouWakeListener"
        };
        t.Start();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Allow genuine process shutdown on Windows logoff / shutdown instead of hiding to tray
        if (MainWindow is MainWindow mw)
            mw.PrepareForSystemShutdown();
        base.OnSessionEnding(e);
    }

    internal void RequestDesktopShutdown(int exitCode = 0)
    {
        if (!IsDesktopMainSession) return;

        // Fail-safe watchdog: if WPF Dispatcher fails to pump ShutdownCallback (e.g. due to a native WinForms modal filter),
        // force process termination within 1.5s so HexGem.exe never lingers in Task Manager.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(1500);
            DiagnosticLogger.Warn("EXIT", "Shutdown watchdog forcing process termination after timeout.");
            ReleaseSyncObjects();
            Environment.Exit(exitCode);
        })
        {
            IsBackground = true,
            Name = "HaidouExitWatchdog"
        };
        watchdog.Start();

        try
        {
            Shutdown(exitCode);
        }
        catch
        {
            ReleaseSyncObjects();
            Environment.Exit(exitCode);
        }
    }

    private void ReleaseSyncObjects()
    {
        if (Interlocked.Exchange(ref _exitCleanupDone, 1) != 0) return;
        try { _exitSignal?.Set(); } catch { }
        try { _showMainEvent?.Dispose(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        try { _exitSignal?.Dispose(); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSyncObjects();
        base.OnExit(e);

        if (IsDesktopMainSession && !_isCliMode)
        {
            DiagnosticLogger.Info("EXIT", $"Application.OnExit reached (code={e.ApplicationExitCode}); terminating process.");
            // Ensure background COM / WinForms tray / WinRT OCR MTA threads never keep the EXE locked after user exits
            Environment.Exit(e.ApplicationExitCode);
        }
    }

    private static async Task SyncBundleAsync(string outPath)
    {
        var catalog = new CatalogService();
        var service = new AramkitTelemetryService();
        var bag = new ConcurrentDictionary<string, AramkitHeroGuide>(StringComparer.OrdinalIgnoreCase);

        using var sem = new SemaphoreSlim(8);
        var tasks = catalog.Champions.Select(async champ =>
        {
            await sem.WaitAsync();
            try
            {
                AramkitHeroGuide guide = await service.FetchHeroGuideAsync(champ.Id, CancellationToken.None);
                bag[champ.Id.ToLowerInvariant()] = guide;
            }
            catch
            {
                // Skip individual transient failures
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);

        string? dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(
            bag.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value),
            new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(outPath, json);
    }
}
