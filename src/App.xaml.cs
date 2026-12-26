using System.Globalization;
using System.IO;
using System.Windows;

namespace AutoClicker;

public partial class App : Application
{
    static Mutex? _single;
    static EventWaitHandle? _show;

    /// <summary>The interface is in French, so numbers are too, whatever the language of Windows.</summary>
    public static void SpeakFrench()
    {
        var french = CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = french;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        SpeakFrench();
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            Engine.Stop();
            MessageBox.Show(x.Exception.Message, "AutoClicker", MessageBoxButton.OK, MessageBoxImage.Error);
            if (MainWindow is not { IsLoaded: true }) Shutdown(1); // startup failed: do not linger in the background
        };

        if (e.Args.Length >= 2 && e.Args[0] == "--play") { PlayAndExit(e.Args[1]); return; }

        _single = new Mutex(false, "AutoClicker.SingleInstance");
        try
        {
            // When restarting as administrator, the old instance takes a moment to close.
            if (!_single.WaitOne(e.Args.Contains("--restart") ? 5000 : 0))
            {
                // Already running: ask the other instance to come forward.
                if (EventWaitHandle.TryOpenExisting(ShowEvent, out var show))
                {
                    Native.AllowSetForegroundWindow(-1);
                    show.Set();
                }
                Shutdown();
                return;
            }
        }
        catch (AbandonedMutexException) { }
        catch (UnauthorizedAccessException) { }

        Hooks.Start();
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        try
        {
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
            ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.ComeForward), null, -1, false);
        }
        catch (UnauthorizedAccessException) { } // the other instance is elevated
    }

    const string ShowEvent = "AutoClicker.Show";

    /// <summary><c>AutoClicker.exe --play "My macro"</c>: plays a macro without a window, for a shortcut or a scheduled task.</summary>
    void PlayAndExit(string nameOrFile)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var overlay = new Overlay();
        void Quit(string? error)
        {
            if (error != null) MessageBox.Show(error, "AutoClicker", MessageBoxButton.OK, MessageBoxImage.Warning);
            Hooks.Stop();
            Shutdown(error == null ? 0 : 1);
        }
        Macro macro;
        try { macro = Store.Load(File.Exists(nameOrFile) ? nameOrFile : Store.FileOf(nameOrFile)); }
        catch (Exception x) when (x is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { Quit($"Impossible de lire la macro « {nameOrFile} ». {x.Message}"); return; }

        if (!macro.Trusted)
        {
            if (MessageBox.Show(AutoClicker.MainWindow.TrustQuestion(macro), "AutoClicker", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) { Quit(null); return; }
            try { Store.Trust(macro); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // read-only folder: ask again next time
        }

        var stopName = Store.LoadSettings().HotStop;
        var stop = Hotkey.Parse(stopName);
        Hooks.HotkeyHandler = (h, down) =>
        {
            if (h.Key != stop?.Key) return false;
            if (down) Engine.Stop();
            return true;
        };
        Hooks.Start();
        Engine.Finished += (error, _) => Dispatcher.BeginInvoke(() => { overlay.Close(); Quit(error); });
        overlay.Say($"Lecture de « {macro.Name} »", stopName + " pour arrêter", false);
        Engine.PlayMacro(macro);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Engine.Stop();
        Hooks.Stop();
        base.OnExit(e);
    }

    /// <summary>Restarts the program with administrator rights. False if the user declines.</summary>
    public static bool RestartElevated()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
        Current.Shutdown();
        return true;
    }
}
