using System.Windows;
using System.Windows.Threading;
using ZapretControl.Services;

namespace ZapretControl;

public partial class App : Application
{
    private const string MutexName = @"Local\ZapretControl.SingleInstance.3";
    private const string ShowEventName = @"Local\ZapretControl.Show.3";
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private Thread? _showListener;
    private bool _ownsMutex;

    public AppHost Host { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _mutex = new Mutex(true, MutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            // A scheduled resume must never pop up or wake the tray window. A live GUI owns the mutex and its heartbeat handles the deadline.
            if (PauseResumeScheduler.TryReadArgument(e.Args, out _)) { Shutdown(0); return; }
            try
            {
                using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }
        if (PauseResumeScheduler.TryReadArgument(e.Args, out long expectedDeadline))
        {
            RunScheduledResume(expectedDeadline);
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        DispatcherUnhandledException += OnUnhandled;
        try { Host = new AppHost(); }
        catch (Exception ex)
        {
            UiTranslator.MsgBox("Не удалось запустить Zapret Control Panel:\n\n" + ex.Message, "Zapret Control Panel", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        // Apply the saved accent before any view is created so even the first frame has the chosen colour.
        AccentTheme.Apply(Host.Bypass.Settings.AccentColor);
        Localizer.Use(Host.Bypass.Settings.UiLanguage);
        UiTranslator.Start();
        var window = new MainWindow(Host, e.Args);
        MainWindow = window;
        _showListener = new Thread(() =>
        {
            try
            {
                while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(() => window.RestoreFromTray());
            }
            catch { }
        }) { IsBackground = true, Name = "ZapretControl.SingleInstance" };
        _showListener.Start();
        // Cold-boot scheduled task starts with --minimized. MainWindow initializes asynchronously in Loaded
        // (scheduled-task migration, service check), which can block the UI thread before WPF paints its first frame.
        // Do not present an unpainted black window during that work: keep the startup-only window fully transparent,
        // inactive and off the taskbar; HideToTray restores Opacity before hiding it for the rest of the session.
        if (StartupRegistration.ShouldStartHidden(Host.Bypass.Settings.StartMinimized, e.Args))
        {
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
        }
        window.Show();
    }

    /// <summary>Hidden background mode used only by the one-shot Task Scheduler action when the GUI is fully closed.</summary>
    private void RunScheduledResume(long expectedDeadlineUtcTicks)
    {
        try
        {
            Host = new AppHost();
            var result = Host.Bypass.ResumeScheduledPauseAsync(expectedDeadlineUtcTicks).GetAwaiter().GetResult();
            Shutdown(result.Ok ? 0 : 2);
        }
        catch (Exception ex)
        {
            try { Host?.Log.Error("ПАУЗА", "Ошибка фонового возобновления по заданию Windows: " + ex.Message); } catch { }
            Shutdown(3);
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { Host?.Log.Error("СБОЙ", e.Exception.ToString()); } catch { }
        try
        {
            UiTranslator.MsgBox("Произошла ошибка интерфейса:\n\n" + e.Exception.Message + "\n\nПодробности сохранены в журнале.", "Zapret Control Panel", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { }
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _showEvent?.Set(); _showEvent?.Dispose(); } catch { }
        try { if (_ownsMutex) _mutex?.ReleaseMutex(); _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
