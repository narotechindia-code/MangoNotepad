using MangoNotepad.App.Services;
using MangoNotepad.App.Views;
using MangoNotepad.Core.Cloud;
using MangoNotepad.Core.Models;
using MangoNotepad.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;

namespace MangoNotepad.App;

public partial class App : Application
{
    private static readonly List<MainWindow> ActiveWindows = [];

    public static IServiceProvider Services { get; private set; } = null!;
    public static AppPaths Paths { get; private set; } = null!;
    public static AppSettings Settings { get; set; } = null!;
    public static MangoDatabase Database { get; private set; } = null!;
    public static NaroSpaceAuthClient AuthClient { get; private set; } = null!;
    public static NaroSpaceOAuthClient OAuthClient { get; private set; } = null!;
    public static NaroSpaceBackupService BackupService { get; private set; } = null!;
    public static UpdateService Updater { get; private set; } = null!;
    public static string? StartupFilePath { get; private set; }

    private static DispatcherTimer? _autoCloudSyncTimer;

    public static IReadOnlyList<MainWindow> OpenWindows => ActiveWindows;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        InitializeServices();

        // Parse command-line file activation (supports double-clicking .txt / .mnote)
        var cmdArgs = Environment.GetCommandLineArgs();
        if (cmdArgs.Length > 1 && File.Exists(cmdArgs[1]))
        {
            StartupFilePath = Path.GetFullPath(cmdArgs[1]);
        }

        var mainWindow = CreateNewWindow(windowId: "main", initialFilePath: StartupFilePath, restoreSession: Settings.RestorePreviousSession);
        mainWindow.Activate();
    }

    private static void InitializeServices()
    {
        if (Services is not null) return;

        string? packagedFolder = null;
        try
        {
            if (AppPaths.DetectPackagedIdentity())
            {
                packagedFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
            }
        }
        catch { }

        Paths = AppPaths.ResolveCurrent(packagedFolder);
        Settings = FileRepository.LoadSettings(Paths.SettingsPath);

        Database = new MangoDatabase(Paths.DatabasePath);
        Database.Initialize();

        ICredentialVault vault = new WindowsCredentialVault(Paths);
        AuthClient = new NaroSpaceAuthClient(vault);
        if (string.IsNullOrWhiteSpace(Settings.OAuthClientId) ||
            string.Equals(Settings.OAuthClientId, "ns_client_mangonotepad", StringComparison.Ordinal))
        {
            Settings.OAuthClientId = NaroSpaceConfig.DefaultOAuthClientId;
        }
        OAuthClient = new NaroSpaceOAuthClient(vault)
        {
            ClientId = Settings.OAuthClientId
        };
        BackupService = new NaroSpaceBackupService(Database, AuthClient, Paths);
        Updater = new UpdateService();

        var collection = new ServiceCollection();
        collection.AddSingleton(Paths);
        collection.AddSingleton(Settings);
        collection.AddSingleton(Database);
        collection.AddSingleton<ICredentialVault>(vault);
        collection.AddSingleton(AuthClient);
        collection.AddSingleton(OAuthClient);
        collection.AddSingleton(BackupService);
        collection.AddSingleton<ThemeService>();
        Services = collection.BuildServiceProvider();

        ConfigureAutoCloudSyncTimer();
    }

    public static void ConfigureAutoCloudSyncTimer()
    {
        if (_autoCloudSyncTimer is null)
        {
            _autoCloudSyncTimer = new DispatcherTimer();
            _autoCloudSyncTimer.Tick += async (_, _) =>
            {
                if (!Settings.CloudBackupEnabled || !AuthClient.Session.IsConnected)
                    return;
                try
                {
                    await BackupService.RunCloudBackupAsync();
                }
                catch { }
            };
        }

        _autoCloudSyncTimer.Stop();
        if (Settings.CloudBackupEnabled)
        {
            int mins = Math.Clamp(Settings.BackupFrequencyMinutes, 5, 120);
            _autoCloudSyncTimer.Interval = TimeSpan.FromMinutes(mins);
            _autoCloudSyncTimer.Start();
        }
    }

    public static MainWindow CreateNewWindow(
        string? windowId = null,
        string? initialFilePath = null,
        bool restoreSession = false)
    {
        string id = string.IsNullOrWhiteSpace(windowId) ? $"win-{Guid.NewGuid():N}" : windowId;
        var window = new MainWindow(id, initialFilePath, restoreSession);
        ActiveWindows.Add(window);
        window.Closed += (_, _) =>
        {
            ActiveWindows.Remove(window);
            if (ActiveWindows.Count == 0)
            {
                try
                {
                    _ = FileRepository.SaveSettingsAsync(Paths.SettingsPath, Settings);
                }
                catch { }
            }
        };
        return window;
    }

    public static async Task SaveSettingsAsync()
    {
        try
        {
            await FileRepository.SaveSettingsAsync(Paths.SettingsPath, Settings);
        }
        catch
        {
            // Keep app running even if settings file write temporarily fails
        }
    }

    public static void ApplyThemeToAllWindows(AppThemePreference preference)
    {
        Settings.Theme = preference;
        foreach (var win in ActiveWindows)
        {
            win.ApplyTheme(preference);
        }
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            // Emergency recovery flush of all dirty tabs before terminating
            foreach (var win in ActiveWindows)
            {
                win.EmergencySaveRecovery();
            }

            string logFile = Path.Combine(Paths.LogsFolder, $"crash-{DateTime.Now:yyyyMMdd}.log");
            string entry = $"[{DateTimeOffset.Now:O}] {e.Exception.GetType().Name}: {e.Exception.Message}\n{e.Exception.StackTrace}\n\n";
            File.AppendAllText(logFile, entry);
        }
        catch
        {
            // Avoid secondary crash inside crash handler
        }
    }
}
