using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Zonix.Audio;
using Zonix.Browser;
using Zonix.Hotkeys;
using Zonix.Services;
using Zonix.Soundboard;
using Zonix.ViewModels;
using Zonix.Views;

namespace Zonix;

public partial class App : Application
{
    private readonly LogFile _log = new(AppFolders.Logs);
    private SingleInstance? _instance;
    private AudioDeviceService? _devices;
    private AudioMixerService? _mixer;
    private MicrophoneService? _microphones;
    private PushToTalk? _talk;
    private VoiceService? _voice;
    private SoundPlayer? _player;
    private SoundDeckStore? _soundDeck;
    private ThemeService? _themes;
    private SettingsStore? _settings;
    private BrowserLink? _browser;
    private HotkeyService? _hotkeys;
    private TrayIcon? _tray;
    private ChromeWindow? _chromeSteps;
    private bool _isCrashing;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartLogging();

        // A test copy has its own settings, so it may run next to your own Zonix.
        var name = AppFolders.TestFolder is { } folder ? $"Zonix-{folder.ToUpperInvariant().Replace('\\', '/')}" : "Zonix";
        _instance = SingleInstance.TryStart(name, () => Dispatcher.InvokeAsync(() => (MainWindow as MainWindow)?.Open()));
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        _log.Append("Start", $"Zonix {GetType().Assembly.GetName().Version?.ToString(3)} on {Environment.OSVersion.VersionString}");
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        _settings = new SettingsStore();
        _themes = new ThemeService(_settings, this);
        _devices = new AudioDeviceService();
        _mixer = new AudioMixerService(_devices, new AppRoutingService());
        _microphones = new MicrophoneService(_devices);
        _talk = new PushToTalk(_microphones, _settings);
        _voice = new VoiceService(_devices);
        _player = new SoundPlayer(_devices);
        _soundDeck = new SoundDeckStore();
        _browser = new BrowserLink(_settings);
        _hotkeys = new HotkeyService();

        var main = new MainViewModel(
            _mixer, _microphones, _talk, _voice, new SoundLibrary(_soundDeck, AppFolders.Sounds), _player, _browser,
            new AppIconService(), _themes, _settings, _hotkeys, new StartupService(Environment.ProcessPath), Dispatcher);
        var window = new MainWindow(main);
        MainWindow = window;
        _themes.Attach(window);
        _tray = new TrayIcon(main, window.Open, window.Close);
        window.HiddenInTray += ShowTrayHint;
        main.Chrome.OpenRequested += () => ShowChromeSteps(main.Chrome);

        if (e.Args.Contains(StartupService.TrayArgument))
            main.SetWindowVisible(false);
        else
            window.Show();

        _mixer.Start();
        _microphones.Start();
        _talk.Start();
        _voice.Start();
        _player.Start();
        _browser.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _hotkeys?.Dispose();
        _browser?.Dispose();
        _themes?.Dispose();
        _mixer?.Dispose();
        _voice?.Dispose();
        _talk?.Dispose(); // Before the microphones, which still have to unmute.
        _microphones?.Dispose();
        _player?.Dispose();
        _devices?.Dispose(); // After the ones that use it.
        _soundDeck?.Dispose(); // Writes the last change, like the settings below.
        _settings?.Dispose(); // Writes the last change.
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void ShowChromeSteps(ChromeViewModel chrome)
    {
        if (_chromeSteps is null)
        {
            _chromeSteps = new ChromeWindow(chrome) { Owner = MainWindow };
            _chromeSteps.Closed += (_, _) => _chromeSteps = null;
            _themes!.Attach(_chromeSteps);
            _chromeSteps.Show();
        }

        _chromeSteps.Activate();
    }

    /// <summary>Only the first time, so you know where the window went.</summary>
    private void ShowTrayHint()
    {
        if (_settings!.Current.TrayHintShown)
            return;

        _settings.Current.TrayHintShown = true;
        _settings.Save();
        _tray!.ShowMessage("Zonix is still running", "Click its icon next to the clock to open it again.");
    }

    // ---- Problems ----

    private void StartLogging()
    {
        Trace.Listeners.Add(_log);
        DispatcherUnhandledException += OnWindowError;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => _log.Append("Crash", $"{e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Trace.TraceError($"Background work failed: {e.Exception}");
    }

    private void OnWindowError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log.Append("Crash", e.Exception.ToString());
        e.Handled = true;
        if (_isCrashing)
            return;

        // Going on after an unknown error could do strange things to your sound. Close properly instead.
        _isCrashing = true;
        MessageBox.Show(
            $"Zonix ran into a problem and has to close. Your settings are safe.\n\nDetails are in:\n{Path.Combine(AppFolders.Logs, "zonix.log")}",
            "Zonix", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
