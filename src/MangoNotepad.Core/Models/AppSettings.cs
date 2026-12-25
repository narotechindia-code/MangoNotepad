namespace MangoNotepad.Core.Models;

public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

public sealed class AppSettings
{
    // Appearance
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public bool ShowStatusBar { get; set; } = true;
    public bool ShowLineNumbers { get; set; } = false;

    // Editor
    public string FontFamily { get; set; } = "Segoe UI Variable Text";
    public double FontSize { get; set; } = 14;
    public bool WordWrap { get; set; } = true;
    public int DefaultZoomPercent { get; set; } = 100;
    public DocumentMode DefaultDocumentMode { get; set; } = DocumentMode.PlainText;
    public TextEncodingKind DefaultEncoding { get; set; } = TextEncodingKind.Utf8;
    public LineEndingKind DefaultLineEnding { get; set; } = LineEndingKind.CrLf;
    public bool AutoSaveEnabled { get; set; } = true;
    public int AutoSaveIntervalSeconds { get; set; } = 5;
    public bool SpellCheckEnabled { get; set; } = true;

    // Tabs
    public bool RestorePreviousSession { get; set; } = true;
    public bool ConfirmCloseUnsaved { get; set; } = true;
    public bool ReopenClosedTabShortcutEnabled { get; set; } = true;
    public bool OpenNewTabOnStartupIfEmpty { get; set; } = true;

    // Cloud & Backup
    public bool CloudBackupEnabled { get; set; } = false;
    public int BackupFrequencyMinutes { get; set; } = 15;
    public string OAuthClientId { get; set; } = "ns_client_faf80f7984ca94f4ec5c0308";
    public string? LocalBackupFolder { get; set; }
    public DateTimeOffset? LastBackupAt { get; set; }
    public string? LastBackupSummary { get; set; }

    // Session info
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 740;
    public bool WindowMaximized { get; set; } = false;
}
