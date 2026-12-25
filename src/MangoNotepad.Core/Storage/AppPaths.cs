using System.Runtime.InteropServices;

namespace MangoNotepad.Core.Storage;

public sealed class AppPaths
{
    public const string PortableMarkerFile = "portable.marker";

    public bool IsPortable { get; }
    public bool IsPackaged { get; }
    public string DataRoot { get; }
    public string DatabasePath { get; }
    public string SettingsPath { get; }
    public string RecoveryFolder { get; }
    public string AssetsCacheFolder { get; }
    public string BackupsFolder { get; }
    public string LogsFolder { get; }
    public string CredentialVaultFile { get; }

    private AppPaths(bool isPortable, bool isPackaged, string dataRoot)
    {
        IsPortable = isPortable;
        IsPackaged = isPackaged;
        DataRoot = dataRoot;
        DatabasePath = Path.Combine(dataRoot, "mangonotepad.db");
        SettingsPath = Path.Combine(dataRoot, "settings.json");
        RecoveryFolder = Path.Combine(dataRoot, "recovery");
        AssetsCacheFolder = Path.Combine(dataRoot, "assets");
        BackupsFolder = Path.Combine(dataRoot, "backups");
        LogsFolder = Path.Combine(dataRoot, "logs");
        CredentialVaultFile = Path.Combine(dataRoot, "vault.dat");

        EnsureDirectories();
    }

    public static AppPaths ResolveCurrent(string? packagedLocalFolderOverride = null)
    {
        string baseDir = AppContext.BaseDirectory;
        bool isPackaged = DetectPackagedIdentity();
        bool isPortable = !isPackaged && File.Exists(Path.Combine(baseDir, PortableMarkerFile));

        if (isPortable)
        {
            string besideExe = Path.Combine(baseDir, "Data");
            if (TryEnsureWritable(besideExe))
            {
                return new AppPaths(isPortable: true, isPackaged: false, dataRoot: besideExe);
            }

            // Safe fallback if portable directory is read-only (e.g. extracted under Program Files or read-only USB)
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MangoNotepad-Portable");
            return new AppPaths(isPortable: true, isPackaged: false, dataRoot: fallback);
        }

        if (isPackaged)
        {
            string pkgRoot = !string.IsNullOrWhiteSpace(packagedLocalFolderOverride)
                ? packagedLocalFolderOverride
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MangoNotepad-Installed");
            return new AppPaths(isPortable: false, isPackaged: true, dataRoot: pkgRoot);
        }

        string installedRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MangoNotepad");
        return new AppPaths(isPortable: false, isPackaged: false, dataRoot: installedRoot);
    }

    public static AppPaths CreateForTesting(string customRoot, bool isPortable = false) =>
        new(isPortable, isPackaged: false, customRoot);

    private void EnsureDirectories()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(RecoveryFolder);
        Directory.CreateDirectory(AssetsCacheFolder);
        Directory.CreateDirectory(BackupsFolder);
        Directory.CreateDirectory(LogsFolder);
    }

    private static bool TryEnsureWritable(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            string probe = Path.Combine(path, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);

    public static bool DetectPackagedIdentity()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            int length = 0;
            int result = GetCurrentPackageFullName(ref length, null);
            // ERROR_INSUFFICIENT_BUFFER (122) means a package identity exists.
            // APPMODEL_ERROR_NO_PACKAGE (15700) means unpackaged.
            return result == 122;
        }
        catch
        {
            return false;
        }
    }
}
