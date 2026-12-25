using MangoNotepad.App.Services;
using MangoNotepad.Core.Cloud;
using MangoNotepad.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MangoNotepad.App.Controls;

public sealed partial class SettingsView : UserControl
{
    private Window? _ownerWindow;
    private bool _loading;
    private string? _pendingOtpId;
    private UpdateCheckResult? _availableUpdate;

    public event EventHandler? BackRequested;
    public event EventHandler? EditorPreferencesChanged;
    public event EventHandler? ShowShortcutsRequested;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void Attach(Window ownerWindow)
    {
        _ownerWindow = ownerWindow;
        LoadFromAppState();
    }

    public void LoadFromAppState()
    {
        _loading = true;
        try
        {
            var s = App.Settings;

            ThemeCombo.SelectedIndex = s.Theme switch
            {
                AppThemePreference.Light => 1,
                AppThemePreference.Dark => 2,
                _ => 0
            };

            SelectComboByContent(FontFamilyCombo, s.FontFamily);
            FontSizeBox.Value = Math.Clamp(s.FontSize, 8, 48);
            WordWrapToggle.IsOn = s.WordWrap;
            AutoSaveToggle.IsOn = s.AutoSaveEnabled;
            SpellCheckToggle.IsOn = s.SpellCheckEnabled;
            DefaultZoomBox.Value = Math.Clamp(s.DefaultZoomPercent, 50, 400);
            RestoreSessionToggle.IsOn = s.RestorePreviousSession;
            ConfirmCloseToggle.IsOn = s.ConfirmCloseUnsaved;

            AutoCloudSyncToggle.IsOn = s.CloudBackupEnabled;
            SyncFrequencyCombo.SelectedIndex = s.BackupFrequencyMinutes switch
            {
                <= 5 => 0,
                <= 15 => 1,
                <= 30 => 2,
                _ => 3
            };

            AboutVersionText.Text = $"MangoNotepad {UpdateService.CurrentVersion}";
            EditionInfoText.Text = App.Paths.IsPortable
                ? "Edition: Portable (self-contained, no installation required)"
                : App.Paths.IsPackaged
                    ? "Edition: Installed (MSIX package)"
                    : "Edition: Installed Desktop (NSIS)";
            DataPathText.Text = $"Data directory: {App.Paths.DataRoot}";

            RefreshAccountUI();
            RefreshBackupUI();
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshAccountUI()
    {
        var session = App.AuthClient.Session;
        if (session.IsConnected && session.User is not null)
        {
            AccountStatusTitle.Text = $"{session.User.DisplayName} (@{session.User.Username})";
            AccountStatusSub.Text = session.IsExpired
                ? "Session expired — please sign in again."
                : $"{session.User.Email} · {session.AuthMethod}";

            string? fp = session.LinkFingerprint ?? App.OAuthClient.GetStoredFingerprint();
            if (!string.IsNullOrEmpty(fp))
            {
                LinkFingerprintText.Text = $"SHA-256 Link ID: {fp[..16]}…{fp[^8..]}";
                LinkFingerprintText.Visibility = Visibility.Visible;
            }
            else
            {
                LinkFingerprintText.Visibility = Visibility.Collapsed;
            }

            SignInPanel.Visibility = Visibility.Collapsed;
            DisconnectButton.Visibility = Visibility.Visible;
        }
        else
        {
            AccountStatusTitle.Text = "Not connected to NaroSpace";
            AccountStatusSub.Text = "Sign in securely in your browser using OAuth 2.0 + PKCE (SHA-256).";
            LinkFingerprintText.Visibility = Visibility.Collapsed;
            SignInPanel.Visibility = Visibility.Visible;
            DisconnectButton.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshBackupUI()
    {
        LastBackupText.Text = App.BackupService.LastBackupAt.HasValue
            ? $"Last backup: {App.BackupService.LastBackupAt.Value.ToLocalTime():g}"
            : "Last backup: Never";
    }

    private void ShowInfo(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        ApiStatusBar.Message = message;
        ApiStatusBar.Severity = severity;
        ApiStatusBar.IsOpen = true;
    }

    private static void SelectComboByContent(ComboBox combo, string target)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Content?.ToString(), target, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) =>
        BackRequested?.Invoke(this, EventArgs.Empty);

    private void OnShowShortcutsClick(object sender, RoutedEventArgs e) =>
        ShowShortcutsRequested?.Invoke(this, EventArgs.Empty);

    private async void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeCombo.SelectedItem is not ComboBoxItem item) return;
        var pref = item.Tag?.ToString() switch
        {
            "Light" => AppThemePreference.Light,
            "Dark" => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };
        App.ApplyThemeToAllWindows(pref);
        await App.SaveSettingsAsync();
    }

    private async void OnEditorSettingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (FontFamilyCombo.SelectedItem is ComboBoxItem fontItem && fontItem.Content is string fontName)
            App.Settings.FontFamily = fontName;
        EditorPreferencesChanged?.Invoke(this, EventArgs.Empty);
        await App.SaveSettingsAsync();
    }

    private async void OnFontSizeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue)) return;
        App.Settings.FontSize = Math.Clamp(args.NewValue, 8, 48);
        EditorPreferencesChanged?.Invoke(this, EventArgs.Empty);
        await App.SaveSettingsAsync();
    }

    private async void OnDefaultZoomChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue)) return;
        App.Settings.DefaultZoomPercent = Math.Clamp((int)Math.Round(args.NewValue), 50, 400);
        await App.SaveSettingsAsync();
    }

    private async void OnEditorToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.WordWrap = WordWrapToggle.IsOn;
        App.Settings.AutoSaveEnabled = AutoSaveToggle.IsOn;
        App.Settings.SpellCheckEnabled = SpellCheckToggle.IsOn;
        EditorPreferencesChanged?.Invoke(this, EventArgs.Empty);
        await App.SaveSettingsAsync();
    }

    private async void OnTabToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.RestorePreviousSession = RestoreSessionToggle.IsOn;
        App.Settings.ConfirmCloseUnsaved = ConfirmCloseToggle.IsOn;
        await App.SaveSettingsAsync();
    }

    private async void OnAutoCloudSyncToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.CloudBackupEnabled = AutoCloudSyncToggle.IsOn;
        App.ConfigureAutoCloudSyncTimer();
        await App.SaveSettingsAsync();

        if (AutoCloudSyncToggle.IsOn && !App.AuthClient.Session.IsConnected)
        {
            ShowInfo("Auto-sync enabled. Sign in to NaroSpace above to link your account.", InfoBarSeverity.Informational);
        }
        else if (AutoCloudSyncToggle.IsOn && !App.BackupService.IsCloudBackupEndpointAvailable)
        {
            ShowInfo("Auto-sync enabled. Cloud upload will activate automatically once /api/v1/backup/* is deployed on NaroSpace.", InfoBarSeverity.Informational);
        }
    }

    private async void OnSyncFrequencyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SyncFrequencyCombo.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), out int mins))
        {
            App.Settings.BackupFrequencyMinutes = mins;
            App.ConfigureAutoCloudSyncTimer();
            await App.SaveSettingsAsync();
        }
    }

    private async void OnBrowserSignInClick(object sender, RoutedEventArgs e)
    {
        BrowserSignInButton.IsEnabled = false;
        CancelBrowserSignInButton.Visibility = Visibility.Visible;
        ShowInfo("Waiting for sign-in in your browser (space.narotech.in)… Complete authorization and you'll be redirected back automatically.", InfoBarSeverity.Informational);

        try
        {
            var (ok, user, message) = await App.OAuthClient.SignInWithBrowserAsync(App.Settings.OAuthClientId);
            if (ok && user is not null)
            {
                string token = App.OAuthClient.GetStoredAccessToken() ?? string.Empty;
                string fp = App.OAuthClient.GetStoredFingerprint() ?? NaroSpaceOAuthClient.ComputeTokenFingerprint(token, user.Uid);
                App.AuthClient.SetOAuthLinkedSession(user, token, fp);
                ShowInfo(message, InfoBarSeverity.Success);
                RefreshAccountUI();
            }
            else
            {
                ShowInfo(message, InfoBarSeverity.Warning);
            }
        }
        finally
        {
            BrowserSignInButton.IsEnabled = true;
            CancelBrowserSignInButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancelBrowserSignInClick(object sender, RoutedEventArgs e)
    {
        App.OAuthClient.CancelPendingSignIn();
    }

    private async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        SignInButton.IsEnabled = false;
        try
        {
            var (ok, msg) = await App.AuthClient.LoginWithPasswordAsync(IdentifierBox.Text, PasswordBox.Password);
            PasswordBox.Password = string.Empty;
            ShowInfo(msg, ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
            RefreshAccountUI();
        }
        finally
        {
            SignInButton.IsEnabled = true;
        }
    }

    private async void OnSendOtpClick(object sender, RoutedEventArgs e)
    {
        SendOtpButton.IsEnabled = false;
        try
        {
            var res = await App.AuthClient.SendLoginOtpAsync(IdentifierBox.Text);
            if (res.Ok && !string.IsNullOrEmpty(res.OtpId))
            {
                _pendingOtpId = res.OtpId;
                OtpPanel.Visibility = Visibility.Visible;
                ShowInfo(res.Message ?? "OTP sent to your email.", InfoBarSeverity.Success);
            }
            else
            {
                ShowInfo(res.Error ?? res.Message ?? "Could not send OTP.", InfoBarSeverity.Warning);
            }
        }
        finally
        {
            SendOtpButton.IsEnabled = true;
        }
    }

    private async void OnVerifyOtpClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_pendingOtpId)) return;
        var (ok, msg) = await App.AuthClient.VerifyLoginOtpAsync(_pendingOtpId, OtpCodeBox.Text);
        ShowInfo(msg, ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
        if (ok)
        {
            _pendingOtpId = null;
            OtpCodeBox.Text = string.Empty;
            OtpPanel.Visibility = Visibility.Collapsed;
            RefreshAccountUI();
        }
    }

    private async void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        await App.OAuthClient.RevokeAndClearAsync();
        await App.AuthClient.DisconnectAsync();
        ShowInfo("Disconnected from NaroSpace and revoked tokens. All local documents remain intact.", InfoBarSeverity.Informational);
        RefreshAccountUI();
    }

    private async void OnCheckApiHealthClick(object sender, RoutedEventArgs e)
    {
        var health = await App.AuthClient.CheckHealthAsync();
        if (health?.Ok == true)
        {
            ShowInfo($"NaroSpace Identity API is online (database: {health.Database}).", InfoBarSeverity.Success);
        }
        else
        {
            ShowInfo("Unable to reach NaroSpace Identity API. MangoNotepad continues working offline.", InfoBarSeverity.Warning);
        }
    }

    private async void OnSyncNowClick(object sender, RoutedEventArgs e)
    {
        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.IsIndeterminate = true;
        try
        {
            var result = await App.BackupService.RunCloudBackupAsync();
            ShowInfo(result.Message, result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
            RefreshBackupUI();
        }
        finally
        {
            BackupProgress.IsIndeterminate = false;
            BackupProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnBackupNowClick(object sender, RoutedEventArgs e)
    {
        if (_ownerWindow is null) return;
        var folder = await DialogService.PickFolderAsync(_ownerWindow);
        string? dest = folder?.Path;

        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.Value = 0;
        var progress = new Progress<double>(v => BackupProgress.Value = v);

        var result = await App.BackupService.CreateLocalSnapshotAsync(dest, progress);
        BackupProgress.Visibility = Visibility.Collapsed;

        App.Settings.LastBackupAt = result.Success ? result.Timestamp : App.Settings.LastBackupAt;
        App.Settings.LastBackupSummary = result.Message;
        await App.SaveSettingsAsync();

        RefreshBackupUI();
        ShowInfo(result.Message, result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private async void OnRestoreBackupClick(object sender, RoutedEventArgs e)
    {
        if (_ownerWindow is null) return;
        var archive = await DialogService.PickOpenBackupArchiveAsync(_ownerWindow);
        if (archive is null) return;

        var destFolder = await DialogService.PickFolderAsync(_ownerWindow);
        if (destFolder is null) return;

        BackupProgress.Visibility = Visibility.Visible;
        BackupProgress.Value = 0;
        var progress = new Progress<double>(v => BackupProgress.Value = v);

        var result = await App.BackupService.RestoreLocalSnapshotAsync(archive.Path, destFolder.Path, progress);
        BackupProgress.Visibility = Visibility.Collapsed;
        ShowInfo(result.Message, result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        UpdateStatusBar.Message = "Checking GitHub Releases for updates…";
        UpdateStatusBar.Severity = InfoBarSeverity.Informational;
        UpdateStatusBar.IsOpen = true;
        try
        {
            var result = await App.Updater.CheckForUpdatesAsync();
            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                UpdateStatusBar.Message = result.ErrorMessage;
                UpdateStatusBar.Severity = InfoBarSeverity.Warning;
            }
            else if (result.UpdateAvailable)
            {
                _availableUpdate = result;
                UpdateStatusBar.Message = $"MangoNotepad v{result.LatestVersion} is available (you have v{result.CurrentVersion}).";
                UpdateStatusBar.Severity = InfoBarSeverity.Success;
                InstallUpdateButton.Visibility = Visibility.Visible;
            }
            else
            {
                _availableUpdate = null;
                UpdateStatusBar.Message = $"You're up to date (MangoNotepad v{result.CurrentVersion}).";
                UpdateStatusBar.Severity = InfoBarSeverity.Success;
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null) return;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Value = 0;
        var progress = new Progress<double>(v => UpdateProgress.Value = v);
        try
        {
            var (ok, msg) = await App.Updater.DownloadAndLaunchInstallerAsync(_availableUpdate, progress);
            UpdateStatusBar.Message = msg;
            UpdateStatusBar.Severity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            UpdateStatusBar.IsOpen = true;
        }
        finally
        {
            UpdateProgress.Visibility = Visibility.Collapsed;
            InstallUpdateButton.IsEnabled = true;
        }
    }

    private void OnVerifyDbClick(object sender, RoutedEventArgs e)
    {
        bool ok = App.Database.CheckIntegrity(out string message);
        ShowInfo(ok ? "SQLite database integrity check passed (ok)." : $"Integrity issue: {message}",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }
}
