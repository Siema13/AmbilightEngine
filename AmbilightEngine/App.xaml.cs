using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AmbilightEngine.Core.Cli;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Models;
using AmbilightEngine.Services;
using Microsoft.UI.Xaml;

namespace AmbilightEngine
{
    public partial class App : Application
    {
        private const uint MbOk = 0x00000000;
        private const uint MbIconInformation = 0x00000040;

        private readonly SingleInstanceManager singleInstanceManager = new();
        private NamedPipeIpcServer? ipcServer;
        private Window? m_window;

        private SettingsStorageService? settingsStorageService;
        private GlobalHotkeyService? GlobalHotkeyService;

        public MainWindow? MainAppWindow { get; private set; }

        public App()
        {
            Log("App() konstruktor: start");
            UnhandledException += (_, e) => Log($"UNHANDLED UI EXCEPTION: {e.Exception}");
            ProcessPowerThrottling.DisableThrottling();
            Log("App() konstruktor: ProcessPowerThrottling.DisableThrottling() OK");
            InitializeComponent();
            Log("App() konstruktor: InitializeComponent() OK");
        }

        // NOWO: logger diagnostyczny do pliku - przetrwa nawet cichą śmierć procesu,
        // bo File.AppendAllText jest synchroniczne i nie wymaga żadnego zewnętrznego
        // systemu logowania. Jedyny sposób, żeby zobaczyć na której linii proces
        // faktycznie umiera, gdy exe kończy się bez żadnego komunikatu w konsoli.
        private static void Log(string message)
        {
            try
            {
                string logPath = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AmbilightEngine", "startup_debug.log");

                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(logPath)!);
                System.IO.File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss.fff} {message}\n");
            }
            catch
            {
                // Logowanie nie może wywrócić startu aplikacji.
            }
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            Log("=== OnLaunched: START ===");

            bool acquired;
            try
            {
                acquired = singleInstanceManager.TryAcquire();
                Log($"TryAcquire() -> {acquired}");
            }
            catch (Exception ex)
            {
                Log($"TryAcquire() WYJATEK: {ex}");

                MessageBox(
                    IntPtr.Zero,
                    $"Nie udało się zainicjalizować blokady jednej instancji.\n\n{ex}",
                    "AmbilightEngine - Błąd startu",
                    MbOk | MbIconInformation);

                Environment.Exit(1);
                return;
            }

            string[] rawArgs = Environment.GetCommandLineArgs();
            string[] cliArgs = rawArgs.Length > 1 ? rawArgs[1..] : Array.Empty<string>();

            if (!acquired)
            {
                Log($"Inna instancja już działa - przekazuję komendę przez Named Pipe IPC ({cliArgs.Length} arg).");

                // Gdy przekazano argumenty CLI (Stream Deck / skrypty), wyślij je bez pokazywania MessageBox.
                // Gdy uruchomiono bez argumentów, poproś działającą instancję o pokazanie okna (--show).
                string[] argsToSend = cliArgs.Length > 0 ? cliArgs : new[] { "--show" };
                // Uruchamiamy na puli wątków, aby nie zakleszczyć SynchronizationContext wątku UI WinUI.
                IpcCommandResponse ipcResult = Task.Run(() => NamedPipeIpcClient.SendAsync(argsToSend, TimeSpan.FromSeconds(3)))
                    .GetAwaiter()
                    .GetResult();

                Log($"IPC wynik: Success={ipcResult.Success}, Message={ipcResult.Message}");

                if (!ipcResult.Success && cliArgs.Length == 0)
                {
                    MessageBox(
                        IntPtr.Zero,
                        "AmbilightEngine jest już uruchomiony.\n\nSprawdź ikonę w zasobniku systemowym.",
                        "AmbilightEngine",
                        MbOk | MbIconInformation);
                }

                Environment.Exit(ipcResult.Success ? 0 : 1);
                return;
            }

            try
            {
                Log("Tworzę MainWindow...");
                var mainWindow = new MainWindow();
                Log("MainWindow utworzone OK.");

                MainAppWindow = mainWindow;
                m_window = mainWindow;

                string[] launchArgs = Environment.GetCommandLineArgs();
                bool startHidden = mainWindow.ShouldStartMinimizedToTray(launchArgs);
                Log($"ShouldStartMinimizedToTray -> {startHidden}");

                m_window.Activate();
                Log("Activate() OK.");

                if (startHidden)
                {
                    mainWindow.StartHiddenToTray();
                    Log("StartHiddenToTray() OK.");
                }

                try
                {
                    Log("Inicjalizuję SettingsStorageService i GlobalHotkeyService...");
                    settingsStorageService = new SettingsStorageService();
                    Log("SettingsStorageService OK.");

                    GlobalHotkeyService = new GlobalHotkeyService(mainWindow);
                    Log("GlobalHotkeyService utworzony OK.");

                    GlobalHotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;

                    var hotkeySettings = settingsStorageService.LoadHotkeySettings();
                    Log("LoadHotkeySettings OK.");

                    GlobalHotkeyService.LoadFromSettings(hotkeySettings);
                    Log("LoadFromSettings OK.");
                }
                catch (Exception ex)
                {
                    Log($"GlobalHotkeyService BŁĄD (złapany, nie przerywa startu): {ex}");
                    System.Diagnostics.Debug.WriteLine(
                        $"Nie udało się zainicjalizować GlobalHotkeyService: {ex.Message}");
                }

                m_window.Closed += OnMainWindowClosed;

                try
                {
                    ipcServer = new NamedPipeIpcServer((cmd, ct) => mainWindow.ExecuteCliCommandAsync(cmd, ct));
                    ipcServer.Start();
                    Log("NamedPipeIpcServer uruchomiony OK.");
                }
                catch (Exception ex)
                {
                    Log($"NamedPipeIpcServer BŁĄD (złapany, nie przerywa startu): {ex}");
                }

                // Jeśli pierwsza instancja została uruchomiona od razu z parametrami CLI, wykonaj je po starcie.
                CliCommand startupCli = CliArgumentParser.Parse(cliArgs);
                if (startupCli.HasExecutableAction)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(500);
                        IpcCommandResponse res = await mainWindow.ExecuteCliCommandAsync(startupCli);
                        Log($"Startowa komenda CLI: Success={res.Success}, Message={res.Message}");
                    });
                }

                Log("=== OnLaunched: KONIEC OK, aplikacja powinna być widoczna ===");
            }
            catch (Exception ex)
            {
                Log($"!!! NIEZŁAPANY WYJĄTEK W OnLaunched: {ex}");

                MessageBox(
                    IntPtr.Zero,
                    $"Krytyczny błąd startu aplikacji.\n\n{ex}",
                    "AmbilightEngine - Błąd krytyczny",
                    MbOk | MbIconInformation);

                Environment.Exit(1);
            }
        }

        private void OnMainWindowClosed(object sender, WindowEventArgs args)
        {
            ipcServer?.Dispose();
            ipcServer = null;

            GlobalHotkeyService?.Dispose();
            GlobalHotkeyService = null;

            singleInstanceManager.Dispose();
        }

        private void OnGlobalHotkeyPressed(string actionId)
        {
            if (MainAppWindow is null)
            {
                return;
            }

            switch (actionId)
            {
                case HotkeyActionIds.ToggleEngine:
                    MainAppWindow.ToggleCommand.Execute(null);
                    break;

                case HotkeyActionIds.Blackout:
                    _ = MainAppWindow.EngineHost.ActivateStaticColorAsync(0, 0, 0);
                    break;

                case HotkeyActionIds.CycleMode:
                case HotkeyActionIds.BrightnessUp:
                case HotkeyActionIds.BrightnessDown:
                case HotkeyActionIds.CycleWhitePreset:
                    System.Diagnostics.Debug.WriteLine(
                        $"DIAG: Akcja skrótu '{actionId}' nie jest jeszcze zaimplementowana w EngineHost.");
                    break;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(
            IntPtr hWnd,
            string text,
            string caption,
            uint type);
    }
}