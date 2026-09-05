using System;
using System.Runtime.InteropServices;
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
        private Window? m_window;

        private SettingsStorageService? settingsStorageService;
        private GlobalHotkeyService? GlobalHotkeyService;

        public MainWindow? MainAppWindow { get; private set; }

        public App()
        {
            Log("App() konstruktor: start");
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

            if (!acquired)
            {
                Log("Inna instancja już działa - kończę proces.");

                MessageBox(
                    IntPtr.Zero,
                    "AmbilightEngine jest już uruchomiony.\n\nSprawdź ikonę w zasobniku systemowym.",
                    "AmbilightEngine",
                    MbOk | MbIconInformation);

                Environment.Exit(0);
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