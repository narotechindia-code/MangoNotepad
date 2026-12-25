using MangoNotepad.App.Controls;
using MangoNotepad.App.Services;
using MangoNotepad.App.ViewModels;
using MangoNotepad.Core.Formats;
using MangoNotepad.Core.Models;
using MangoNotepad.Core.Storage;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace MangoNotepad.App.Views;

public sealed partial class MainWindow : Window
{
    private sealed class SplitPaneState
    {
        public required DocumentTabViewModel Tab { get; set; }
        public required RichDocumentEditor Editor { get; set; }
        public required Border TopAccent { get; set; }
        public required TextBlock HeaderTitle { get; set; }
        public double Weight { get; set; } = 1.0;
    }

    private readonly string _windowId;
    private readonly List<DocumentTabViewModel> _tabs = [];
    private readonly Dictionary<string, TabViewItem> _tabItemMap = new();
    private readonly List<SplitPaneState> _panes = [];
    private readonly PrintService _printService;
    private readonly DispatcherTimer _autoSaveTimer;

    private SplitPaneState? _activePane;
    private DocumentTabViewModel? _draggedSplitTab;
    private bool _suppressEditorEvents;
    private bool _suppressToolbarSync;
    private bool _isClosingConfirmed;
    private bool _isFullScreen;
    private bool _hasUnsavedChangesSinceAutoSave;

    private DocumentTabViewModel? ActiveTab => _activePane?.Tab;
    private RichDocumentEditor? ActiveEditor => _activePane?.Editor;

    public MainWindow(string windowId = "main", string? initialFilePath = null, bool restoreSession = false)
    {
        _windowId = windowId;
        InitializeComponent();

        _printService = new PrintService(this, PrintCanvas);

        // Bind color pickers to toolbar buttons
        TextColorButton.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => ActiveEditor?.SetSelectionTextColor(hex), "Text color");
        HighlightColorButton.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => ActiveEditor?.SetSelectionHighlightColor(hex), "Highlight color");

        // Native Windows 11 Mica chrome + steady solid editing surface
        ThemeService.ApplyMicaBackdrop(this);
        ThemeService.SetWindowIcon(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        ApplyWindowSize();
        ApplyTheme(App.Settings.Theme);
        RegisterKeyboardAccelerators();

        RootGrid.ActualThemeChanged += (_, _) =>
        {
            ThemeService.UpdateTitleBarButtons(this, RootGrid.ActualTheme);
            ThemeService.ApplyEditorSurface(EditorHost, RootGrid.ActualTheme);
            UpdateThemeIcon();
        };

        SettingsOverlay.Attach(this);
        ApplyEditorPreferences();
        RebuildRecentMenu();
        UpdateThemeIcon();
        Closed += OnWindowClosed;

        _autoSaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Clamp(App.Settings.AutoSaveIntervalSeconds, 3, 60))
        };
        _autoSaveTimer.Tick += (_, _) => PerformAutoSaveRecoveryTick();
        _autoSaveTimer.Start();

        _ = InitializeTabsAsync(initialFilePath, restoreSession);
        _ = CheckUpdatesSilentlyAsync();
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            var result = await App.Updater.CheckForUpdatesAsync();
            if (result.UpdateAvailable)
            {
                DispatcherQueue.TryEnqueue(() =>
                    ShowNotification($"MangoNotepad v{result.LatestVersion} is available! Open Settings → About to update.", InfoBarSeverity.Informational));
            }
        }
        catch { }
    }

    // Rock-solid KeyboardAccelerators ensure Ctrl+T, Ctrl+W, Ctrl+S, etc. fire even when RichEditBox/TabView has focus!
    private void RegisterKeyboardAccelerators()
    {
        void Bind(VirtualKey key, VirtualKeyModifiers mods, Action action)
        {
            var accel = new KeyboardAccelerator { Key = key, Modifiers = mods };
            accel.Invoked += (_, args) => { action(); args.Handled = true; };
            RootGrid.KeyboardAccelerators.Add(accel);
        }

        Bind(VirtualKey.T, VirtualKeyModifiers.Control, () => CreateNewTab());
        Bind(VirtualKey.N, VirtualKeyModifiers.Control, () => CreateNewTab());
        Bind(VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ReopenClosedTab);
        Bind(VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => App.CreateNewWindow(restoreSession: false).Activate());
        Bind(VirtualKey.W, VirtualKeyModifiers.Control, async () => { if (ActiveTab is not null) await CloseTabAsync(ActiveTab); });
        Bind(VirtualKey.O, VirtualKeyModifiers.Control, async () => await OpenFileViaDialogAsync());
        Bind(VirtualKey.S, VirtualKeyModifiers.Control, async () => await SaveTabAsync(ActiveTab, false));
        Bind(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, async () => await SaveTabAsync(ActiveTab, true));
        Bind(VirtualKey.P, VirtualKeyModifiers.Control, async () => await PrintActiveAsync());
        Bind(VirtualKey.F, VirtualKeyModifiers.Control, () => OpenFindBar(false));
        Bind(VirtualKey.H, VirtualKeyModifiers.Control, () => OpenFindBar(true));
        Bind(VirtualKey.G, VirtualKeyModifiers.Control, async () => await ShowGoToLineDialogAsync());
        Bind(VirtualKey.D, VirtualKeyModifiers.Control, () => ActiveEditor?.DuplicateActiveBlock());
        Bind(VirtualKey.L, VirtualKeyModifiers.Control, () => ActiveEditor?.SetActiveTextAlignment("Left"));
        Bind(VirtualKey.E, VirtualKeyModifiers.Control, () => ActiveEditor?.SetActiveTextAlignment("Center"));
        Bind(VirtualKey.R, VirtualKeyModifiers.Control, () => ActiveEditor?.SetActiveTextAlignment("Right"));
        Bind(VirtualKey.F3, VirtualKeyModifiers.None, ExecuteFindNext);
        Bind(VirtualKey.F3, VirtualKeyModifiers.Shift, ExecuteFindPrevious);
        Bind(VirtualKey.F5, VirtualKeyModifiers.None, () => ActiveEditor?.InsertTextAtCaret(DateTime.Now.ToString("HH:mm dd-MM-yyyy")));
        Bind(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullScreen);
        Bind(VirtualKey.Enter, VirtualKeyModifiers.Menu, async () => await ShowPropertiesDialogAsync());
        Bind(VirtualKey.Enter, VirtualKeyModifiers.Control, () => ActiveEditor?.InsertPageBreakBlock());
        Bind(VirtualKey.Number0, VirtualKeyModifiers.Control, () => SetZoom(100));
        Bind(VirtualKey.NumberPad0, VirtualKeyModifiers.Control, () => SetZoom(100));
        Bind(VirtualKey.Add, VirtualKeyModifiers.Control, () => AdjustZoom(10));
        Bind(VirtualKey.Subtract, VirtualKeyModifiers.Control, () => AdjustZoom(-10));
        Bind((VirtualKey)187, VirtualKeyModifiers.Control, () => AdjustZoom(10));
        Bind((VirtualKey)189, VirtualKeyModifiers.Control, () => AdjustZoom(-10));
        Bind((VirtualKey)220, VirtualKeyModifiers.Control, () => ActiveEditor?.ClearActiveFormatting()); // Ctrl+\
        Bind((VirtualKey)220, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, AddSplitPaneFromActiveOrNew); // Ctrl+Shift+\
        Bind(VirtualKey.Tab, VirtualKeyModifiers.Control, () => CycleTab(1));
        Bind(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => CycleTab(-1));
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            Bind(VirtualKey.Number1 + i, VirtualKeyModifiers.Control, () => SelectTabByIndex(idx));
        }
        Bind(VirtualKey.Number9, VirtualKeyModifiers.Control, () => SelectTabByIndex(DocumentTabs.TabItems.Count - 1));
    }

    private void ApplyWindowSize()
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            Microsoft.UI.WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.Resize(new SizeInt32(Math.Clamp((int)App.Settings.WindowWidth, 720, 2600), Math.Clamp((int)App.Settings.WindowHeight, 480, 1600)));
            appWindow.Closing += OnAppWindowClosing;
        }
        catch { }
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        ThemeService.ApplyTheme(this, RootGrid, preference);
        ThemeService.ApplyEditorSurface(EditorHost, RootGrid.ActualTheme);
        UpdateThemeIcon();
    }

    private void UpdateThemeIcon()
    {
        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        ThemeToggleIcon.Glyph = isDark ? "\uE706" : "\uE708"; // Sun in dark mode, Moon in light mode
        ToolTipService.SetToolTip(ThemeToggleButton, isDark ? "Switch to light theme" : "Switch to dark theme");
    }

    private async Task InitializeTabsAsync(string? initialFilePath, bool restoreSession)
    {
        bool openedAny = false;
        if (restoreSession && _windowId == "main")
        {
            var savedTabs = App.Database.LoadTabSession(_windowId);
            TabViewItem? toActivate = null;
            foreach (var entry in savedTabs)
            {
                try
                {
                    var vm = await RestoreTabEntryAsync(entry);
                    if (vm is not null)
                    {
                        var item = AddTabViewItem(vm);
                        if (entry.IsActive) toActivate = item;
                        openedAny = true;
                    }
                }
                catch { }
            }
            if (toActivate is not null)
                DocumentTabs.SelectedItem = toActivate;
        }

        if (!string.IsNullOrEmpty(initialFilePath) && File.Exists(initialFilePath))
        {
            await OpenFileAsync(initialFilePath);
            openedAny = true;
        }

        if (!openedAny)
            CreateNewTab();
    }

    private async Task<DocumentTabViewModel?> RestoreTabEntryAsync(TabSessionEntry entry)
    {
        var recovery = App.Database.GetRecoverySnapshot(entry.DocumentId);
        if (recovery is not null && recovery.IsDirty)
        {
            var vm = new DocumentTabViewModel
            {
                TabId = entry.TabId, DocumentId = entry.DocumentId, Title = entry.Title,
                FilePath = !string.IsNullOrEmpty(entry.FilePath) && File.Exists(entry.FilePath) ? entry.FilePath : null,
                Mode = DocumentMode.Enhanced, Encoding = recovery.Encoding, LineEnding = recovery.LineEnding,
                ZoomPercent = Math.Clamp(entry.ZoomPercent, 50, 400), WordWrap = entry.WordWrap, IsDirty = true
            };
            try { vm.RichDocument = MnoteSerializer.DeserializeFromRecovery(recovery.ContentPayload); }
            catch { vm.RichDocument = MnoteDocument.FromPlainText(recovery.ContentPayload, entry.DocumentId, entry.Title); }
            return vm;
        }
        if (!string.IsNullOrEmpty(entry.FilePath) && File.Exists(entry.FilePath))
            return await LoadTabFromDiskAsync(entry.FilePath, entry.DocumentId, entry.ZoomPercent, entry.WordWrap);
        return null;
    }

    private async Task<DocumentTabViewModel> LoadTabFromDiskAsync(string filePath, string? existingDocId = null, int? zoomPercent = null, bool? wordWrap = null)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        var existingRecord = App.Database.FindDocumentByPath(filePath);
        string docId = existingDocId ?? existingRecord?.Id ?? Guid.NewGuid().ToString("N");

        var vm = new DocumentTabViewModel
        {
            DocumentId = docId, Title = Path.GetFileName(filePath), FilePath = filePath,
            Mode = DocumentMode.Enhanced,
            ZoomPercent = Math.Clamp(zoomPercent ?? App.Settings.DefaultZoomPercent, 50, 400),
            WordWrap = wordWrap ?? App.Settings.WordWrap,
            IsPinned = existingRecord?.IsPinned ?? false
        };

        if (ext == MnoteDocument.FileExtension)
        {
            vm.RichDocument = await FileRepository.LoadMnoteAsync(filePath);
            vm.RichDocument.DocumentId = docId;
            vm.Encoding = TextEncodingKind.Utf8;
            vm.LineEnding = LineEndingKind.Lf;
        }
        else
        {
            var decoded = await FileRepository.LoadPlainTextAsync(filePath);
            vm.RichDocument = MnoteDocument.FromPlainText(decoded.Text, docId, Path.GetFileNameWithoutExtension(filePath));
            vm.Encoding = decoded.Encoding;
            vm.LineEnding = decoded.LineEnding;
        }

        vm.IsDirty = false;
        return vm;
    }

    // --- Split View Panes (up to 3 side-by-side with draggable splitters) ---

    private SplitPaneState CreatePaneState(DocumentTabViewModel tab)
    {
        var editor = new RichDocumentEditor();
        editor.SetEditorPreferences(App.Settings.FontFamily, App.Settings.SpellCheckEnabled);
        editor.LoadDocument(tab.RichDocument);
        editor.SetZoom(tab.ZoomPercent);
        editor.SetWordWrap(tab.WordWrap);

        var pane = new SplitPaneState
        {
            Tab = tab,
            Editor = editor,
            TopAccent = new Border { Height = 2, Background = new SolidColorBrush(Colors.Transparent) },
            HeaderTitle = new TextBlock { Text = tab.DisplayHeader, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
        };

        editor.DocumentChanged += (_, _) =>
        {
            if (_suppressEditorEvents) return;
            pane.Tab.IsDirty = true;
            _hasUnsavedChangesSinceAutoSave = true;
            pane.HeaderTitle.Text = pane.Tab.DisplayHeader;
            SyncTabVisual(pane.Tab);
            if (ReferenceEquals(pane, _activePane)) UpdateStatusBar();
        };
        editor.ActiveSelectionChanged += (_, _) =>
        {
            if (ReferenceEquals(pane, _activePane)) { SyncToolbarToActiveEditor(); UpdateStatusBar(); }
        };
        editor.FormatPainterStateChanged += (_, _) =>
        {
            if (ReferenceEquals(pane, _activePane)) FormatPainterToggle.IsChecked = editor.IsFormatPainterActive;
        };
        editor.EditorGotFocus += (_, _) => SetActivePane(pane);

        return pane;
    }

    private void RebuildSplitPanesLayout()
    {
        SplitPanesGrid.Children.Clear();
        SplitPanesGrid.ColumnDefinitions.Clear();

        if (_panes.Count == 0) return;

        bool showPaneHeaders = _panes.Count > 1;
        for (int i = 0; i < _panes.Count; i++)
        {
            var pane = _panes[i];
            int colIndex = i * 2;
            SplitPanesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.2, pane.Weight), GridUnitType.Star), MinWidth = 220 });

            var container = new Grid();
            container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid.SetRow(pane.TopAccent, 0);
            container.Children.Add(pane.TopAccent);

            if (showPaneHeaders)
            {
                var headerBar = new Grid
                {
                    Height = 28,
                    Padding = new Thickness(10, 0, 4, 0),
                    Background = (Brush)Application.Current.Resources["SubtleFillColorTertiaryBrush"],
                    BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
                headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                pane.HeaderTitle.Text = pane.Tab.DisplayHeader;
                Grid.SetColumn(pane.HeaderTitle, 0);
                var closeBtn = new Button
                {
                    Width = 24, Height = 24, Padding = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                    Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }
                };
                ToolTipService.SetToolTip(closeBtn, "Close split pane");
                closeBtn.Click += (_, _) => CloseSplitPane(pane);
                Grid.SetColumn(closeBtn, 1);
                headerBar.Children.Add(pane.HeaderTitle);
                headerBar.Children.Add(closeBtn);
                headerBar.Tapped += (_, _) => SetActivePane(pane);
                Grid.SetRow(headerBar, 1);
                container.Children.Add(headerBar);
            }

            Grid.SetRow(pane.Editor, 2);
            container.Children.Add(pane.Editor);

            Grid.SetColumn(container, colIndex);
            SplitPanesGrid.Children.Add(container);

            // Draggable vertical resize splitter between panes
            if (i < _panes.Count - 1)
            {
                var leftPane = _panes[i];
                var rightPane = _panes[i + 1];
                int splitCol = colIndex + 1;
                SplitPanesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });

                var splitter = new Border
                {
                    Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
                    Width = 6,
                    ManipulationMode = ManipulationModes.TranslateX,
                    Opacity = 0.75
                };
                ToolTipService.SetToolTip(splitter, "Drag to resize panes");
                splitter.PointerEntered += (_, _) => { splitter.Background = new SolidColorBrush(Color.FromArgb(200, 255, 106, 0)); };
                splitter.PointerExited += (_, _) => { splitter.Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"]; };
                splitter.ManipulationDelta += (_, e) =>
                {
                    double totalW = Math.Max(400, SplitPanesGrid.ActualWidth);
                    double totalWeight = _panes.Sum(p => p.Weight);
                    double deltaWeight = (e.Delta.Translation.X / totalW) * totalWeight;
                    if (leftPane.Weight + deltaWeight >= 0.25 && rightPane.Weight - deltaWeight >= 0.25)
                    {
                        leftPane.Weight += deltaWeight;
                        rightPane.Weight -= deltaWeight;
                        SplitPanesGrid.ColumnDefinitions[colIndex].Width = new GridLength(leftPane.Weight, GridUnitType.Star);
                        SplitPanesGrid.ColumnDefinitions[colIndex + 2].Width = new GridLength(rightPane.Weight, GridUnitType.Star);
                    }
                };
                Grid.SetColumn(splitter, splitCol);
                SplitPanesGrid.Children.Add(splitter);
            }
        }

        UpdateActivePaneAccent();
        StatusPanesText.Text = _panes.Count > 1 ? $"{_panes.Count} panes" : string.Empty;
    }

    private void SetActivePane(SplitPaneState pane)
    {
        if (ReferenceEquals(_activePane, pane)) return;
        _activePane = pane;
        UpdateActivePaneAccent();
        SyncTabVisual(pane.Tab);
        SyncToolbarToActiveEditor();
        UpdateStatusBar();
    }

    private void UpdateActivePaneAccent()
    {
        var activeBrush = new SolidColorBrush(Color.FromArgb(255, 255, 106, 0));
        var none = new SolidColorBrush(Colors.Transparent);
        foreach (var p in _panes)
            p.TopAccent.Background = (_panes.Count > 1 && ReferenceEquals(p, _activePane)) ? activeBrush : none;
    }

    private void ShowTabInActivePane(DocumentTabViewModel tab)
    {
        if (_panes.Count == 0)
        {
            var pane = CreatePaneState(tab);
            _panes.Add(pane);
            _activePane = pane;
            RebuildSplitPanesLayout();
            return;
        }

        // If already shown in another pane, just focus that pane
        var existingPane = _panes.FirstOrDefault(p => ReferenceEquals(p.Tab, tab));
        if (existingPane is not null)
        {
            SetActivePane(existingPane);
            return;
        }

        var target = _activePane ?? _panes[0];
        target.Tab.RichDocument = target.Editor.FlushToDocument();
        target.Tab = tab;
        target.HeaderTitle.Text = tab.DisplayHeader;
        _suppressEditorEvents = true;
        try
        {
            target.Editor.SetEditorPreferences(App.Settings.FontFamily, App.Settings.SpellCheckEnabled);
            target.Editor.LoadDocument(tab.RichDocument);
            target.Editor.SetZoom(tab.ZoomPercent);
            target.Editor.SetWordWrap(tab.WordWrap);
        }
        finally { _suppressEditorEvents = false; }

        SyncTabVisual(tab);
        SyncToolbarToActiveEditor();
        UpdateStatusBar();
    }

    private void OpenTabInSplitPane(DocumentTabViewModel tab)
    {
        if (_panes.Any(p => ReferenceEquals(p.Tab, tab)))
        {
            ShowTabInActivePane(tab);
            return;
        }
        if (_panes.Count >= 3)
        {
            ShowNotification("Maximum of 3 side-by-side split panes reached.", InfoBarSeverity.Informational);
            return;
        }
        var pane = CreatePaneState(tab);
        _panes.Add(pane);
        foreach (var p in _panes) p.Weight = 1.0;
        _activePane = pane;
        RebuildSplitPanesLayout();
        SyncTabVisual(tab);
        SyncToolbarToActiveEditor();
        UpdateStatusBar();
    }

    private void AddSplitPaneFromActiveOrNew()
    {
        if (_panes.Count >= 3)
        {
            ShowNotification("Maximum of 3 side-by-side split panes reached.", InfoBarSeverity.Informational);
            return;
        }
        var other = _tabs.FirstOrDefault(t => !_panes.Any(p => ReferenceEquals(p.Tab, t)));
        if (other is null)
            other = CreateNewTab(switchActivePane: false);
        OpenTabInSplitPane(other);
    }

    private void CloseSplitPane(SplitPaneState pane)
    {
        if (_panes.Count <= 1) return;
        pane.Tab.RichDocument = pane.Editor.FlushToDocument();
        _panes.Remove(pane);
        if (ReferenceEquals(_activePane, pane))
            _activePane = _panes[0];
        RebuildSplitPanesLayout();
        UpdateStatusBar();
    }

    // --- Tab Management ---

    public DocumentTabViewModel CreateNewTab(bool switchActivePane = true)
    {
        var vm = new DocumentTabViewModel
        {
            Title = "Untitled", Mode = DocumentMode.Enhanced,
            Encoding = App.Settings.DefaultEncoding, LineEnding = App.Settings.DefaultLineEnding,
            ZoomPercent = App.Settings.DefaultZoomPercent, WordWrap = App.Settings.WordWrap,
            IsDirty = false, RichDocument = new MnoteDocument()
        };
        vm.RichDocument.DocumentId = vm.DocumentId;
        vm.RichDocument.Title = vm.Title;

        var item = AddTabViewItem(vm);
        if (switchActivePane)
        {
            DocumentTabs.SelectedItem = item;
            ShowTabInActivePane(vm);
            CloseSettingsIfOpen();
            ActiveEditor?.FocusPrimaryEditor();
        }
        PersistTabSession();
        return vm;
    }

    private TabViewItem AddTabViewItem(DocumentTabViewModel vm)
    {
        _tabs.Add(vm);
        var tabItem = new TabViewItem
        {
            Header = vm.DisplayHeader, Tag = vm,
            IconSource = new FontIconSource { Glyph = "\uE8A5", FontSize = 12 }
        };
        tabItem.ContextFlyout = BuildTabContextMenu(vm);
        _tabItemMap[vm.TabId] = tabItem;
        DocumentTabs.TabItems.Add(tabItem);
        return tabItem;
    }

    private MenuFlyout BuildTabContextMenu(DocumentTabViewModel vm)
    {
        var menu = new MenuFlyout();
        var splitItem = new MenuFlyoutItem { Text = "Open in split pane (side-by-side)" };
        splitItem.Click += (_, _) => OpenTabInSplitPane(vm);

        var pinItem = new MenuFlyoutItem { Text = vm.IsPinned ? "Unpin notepad" : "Pin notepad" };
        pinItem.Click += (_, _) => TogglePinTab(vm);

        var close = new MenuFlyoutItem { Text = "Close tab" };
        close.Click += async (_, _) => await CloseTabAsync(vm);

        var closeOthers = new MenuFlyoutItem { Text = "Close other tabs" };
        closeOthers.Click += async (_, _) => { foreach (var t in _tabs.Where(x => !ReferenceEquals(x, vm)).ToList()) if (!await CloseTabAsync(t)) break; };

        var reopen = new MenuFlyoutItem { Text = "Reopen closed tab" };
        reopen.Click += (_, _) => ReopenClosedTab();

        var newWin = new MenuFlyoutItem { Text = "Open in new window" };
        newWin.Click += (_, _) => App.CreateNewWindow(initialFilePath: vm.FilePath, restoreSession: false).Activate();

        menu.Items.Add(splitItem);
        menu.Items.Add(pinItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(close);
        menu.Items.Add(closeOthers);
        menu.Items.Add(reopen);
        menu.Items.Add(newWin);
        return menu;
    }

    private void TogglePinTab(DocumentTabViewModel vm)
    {
        vm.IsPinned = !vm.IsPinned;
        RegisterDocumentInDb(vm, string.Empty, 0);
        App.Database.SetPinned(vm.DocumentId, vm.IsPinned);
        RebuildRecentMenu();
        ShowNotification(vm.IsPinned ? $"Pinned {vm.Title}." : $"Unpinned {vm.Title}.", InfoBarSeverity.Informational);
    }

    private void OnPinnedNotesButtonClick(object sender, RoutedEventArgs e)
    {
        PinnedNotesListPanel.Children.Clear();
        if (ActiveTab is not null)
        {
            var pinCurrent = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        new FontIcon { Glyph = "\uE718", FontSize = 12 },
                        new TextBlock { Text = ActiveTab.IsPinned ? $"Unpin \"{ActiveTab.Title}\"" : $"Pin \"{ActiveTab.Title}\"", FontSize = 12.5 }
                    }
                }
            };
            pinCurrent.Click += (_, _) => { TogglePinTab(ActiveTab); PinnedNotesFlyout.Hide(); };
            PinnedNotesListPanel.Children.Add(pinCurrent);
            PinnedNotesListPanel.Children.Add(new MenuFlyoutSeparator());
        }

        var pinned = App.Database.GetPinnedDocuments();
        if (pinned.Count == 0)
        {
            PinnedNotesListPanel.Children.Add(new TextBlock
            {
                Text = "No pinned notepads yet.\nRight-click any tab or click above to pin.",
                FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4)
            });
            return;
        }

        foreach (var doc in pinned)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var openBtn = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock { Text = $"★ {doc.Title}", FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            string? path = doc.FilePath;
            openBtn.Click += async (_, _) =>
            {
                PinnedNotesFlyout.Hide();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    await OpenFileAsync(path);
                else
                {
                    var match = _tabs.FirstOrDefault(t => t.DocumentId == doc.Id);
                    if (match is not null && _tabItemMap.TryGetValue(match.TabId, out var ti))
                        DocumentTabs.SelectedItem = ti;
                }
            };

            var unpinBtn = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(4),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }
            };
            ToolTipService.SetToolTip(unpinBtn, "Unpin");
            unpinBtn.Click += (_, _) =>
            {
                App.Database.SetPinned(doc.Id, false);
                var openMatch = _tabs.FirstOrDefault(t => t.DocumentId == doc.Id);
                if (openMatch is not null) openMatch.IsPinned = false;
                OnPinnedNotesButtonClick(sender, e);
            };

            Grid.SetColumn(openBtn, 0); Grid.SetColumn(unpinBtn, 1);
            row.Children.Add(openBtn); row.Children.Add(unpinBtn);
            PinnedNotesListPanel.Children.Add(row);
        }
    }

    private void SyncTabVisual(DocumentTabViewModel vm)
    {
        if (_tabItemMap.TryGetValue(vm.TabId, out var item)) item.Header = vm.DisplayHeader;
        foreach (var p in _panes.Where(x => ReferenceEquals(x.Tab, vm))) p.HeaderTitle.Text = vm.DisplayHeader;
        if (ReferenceEquals(vm, ActiveTab)) Title = $"{vm.DisplayHeader} — MangoNotepad";
    }

    private async Task<bool> CloseTabAsync(DocumentTabViewModel vm)
    {
        if (vm.IsDirty && App.Settings.ConfirmCloseUnsaved)
        {
            var choice = await DialogService.ShowUnsavedChangesDialogAsync(RootGrid.XamlRoot, vm.Title);
            if (choice == UnsavedChoice.Cancel) return false;
            if (choice == UnsavedChoice.Save && !await SaveTabAsync(vm, false)) return false;
        }

        var pane = _panes.FirstOrDefault(p => ReferenceEquals(p.Tab, vm));
        if (pane is not null) vm.RichDocument = pane.Editor.FlushToDocument();

        App.Database.PushClosedTab(new ClosedTabEntry
        {
            DocumentId = vm.DocumentId, Title = vm.Title, FilePath = vm.FilePath, Mode = DocumentMode.Enhanced,
            Encoding = vm.Encoding, LineEnding = vm.LineEnding, RecoveryContent = vm.SerializeForRecovery(),
            ClosedAt = DateTimeOffset.UtcNow
        });
        App.Database.DeleteRecoverySnapshot(vm.DocumentId);

        if (_tabItemMap.TryGetValue(vm.TabId, out var tabItem))
        {
            DocumentTabs.TabItems.Remove(tabItem);
            _tabItemMap.Remove(vm.TabId);
        }
        _tabs.Remove(vm);

        if (pane is not null)
        {
            if (_panes.Count > 1) CloseSplitPane(pane);
            else if (_tabs.Count > 0) ShowTabInActivePane(_tabs[0]);
            else CreateNewTab();
        }
        else if (_tabs.Count == 0)
        {
            CreateNewTab();
        }

        PersistTabSession();
        return true;
    }

    private void ReopenClosedTab()
    {
        var entry = App.Database.PopClosedTab();
        if (entry is null) { ShowNotification("No recently closed tabs.", InfoBarSeverity.Informational); return; }

        var vm = new DocumentTabViewModel
        {
            DocumentId = entry.DocumentId, Title = entry.Title,
            FilePath = !string.IsNullOrEmpty(entry.FilePath) && File.Exists(entry.FilePath) ? entry.FilePath : null,
            Mode = DocumentMode.Enhanced, Encoding = entry.Encoding, LineEnding = entry.LineEnding,
            ZoomPercent = App.Settings.DefaultZoomPercent, WordWrap = App.Settings.WordWrap, IsDirty = false
        };
        if (!string.IsNullOrEmpty(entry.RecoveryContent))
        {
            try { vm.RichDocument = MnoteSerializer.DeserializeFromRecovery(entry.RecoveryContent); }
            catch { vm.RichDocument = MnoteDocument.FromPlainText(entry.RecoveryContent, entry.DocumentId, entry.Title); }
        }
        var item = AddTabViewItem(vm);
        DocumentTabs.SelectedItem = item;
        ShowTabInActivePane(vm);
        PersistTabSession();
    }

    private void SelectTabByIndex(int index)
    {
        if (DocumentTabs.TabItems.Count == 0) return;
        DocumentTabs.SelectedIndex = Math.Clamp(index, 0, DocumentTabs.TabItems.Count - 1);
    }

    private void CycleTab(int delta)
    {
        int count = DocumentTabs.TabItems.Count;
        if (count <= 1) return;
        DocumentTabs.SelectedIndex = (DocumentTabs.SelectedIndex + delta + count) % count;
    }

    // --- Tab Drag-to-Split ---

    private void OnTabDragStarting(TabView sender, TabViewTabDragStartingEventArgs args)
    {
        if (args.Tab.Tag is DocumentTabViewModel vm && _panes.Count < 3)
        {
            _draggedSplitTab = vm;
            SplitDropZone.Visibility = Visibility.Visible;
        }
    }

    private void OnSplitDropZoneDragOver(object sender, DragEventArgs e)
    {
        if (_draggedSplitTab is not null)
            e.AcceptedOperation = DataPackageOperation.Move;
    }

    private void OnSplitDropZoneDrop(object sender, DragEventArgs e)
    {
        SplitDropZone.Visibility = Visibility.Collapsed;
        if (_draggedSplitTab is not null)
        {
            OpenTabInSplitPane(_draggedSplitTab);
            _draggedSplitTab = null;
        }
    }

    // --- Toolbar & Status Sync ---

    private void ApplyEditorPreferences()
    {
        StatusBar.Visibility = App.Settings.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
        StatusBarMenuToggle.IsChecked = App.Settings.ShowStatusBar;
        foreach (var p in _panes)
        {
            p.Editor.SetEditorPreferences(App.Settings.FontFamily, App.Settings.SpellCheckEnabled);
            p.Editor.SetZoom(p.Tab.ZoomPercent);
        }
        ThemeService.ApplyEditorSurface(EditorHost, RootGrid.ActualTheme);
    }

    private void SyncToolbarToActiveEditor()
    {
        if (ActiveEditor is null) return;
        _suppressToolbarSync = true;
        try
        {
            var (b, i, u, s, fontName, fontSize, _) = ActiveEditor.GetActiveFormatState();
            BoldToggle.IsChecked = b;
            ItalicToggle.IsChecked = i;
            UnderlineToggle.IsChecked = u;
            StrikeToggle.IsChecked = s;
            FormatPainterToggle.IsChecked = ActiveEditor.IsFormatPainterActive;

            if (!string.IsNullOrEmpty(fontName)) SelectComboItem(FontFamilyPicker, fontName);
            SelectComboItem(FontSizePicker, Math.Round(fontSize).ToString());
        }
        finally { _suppressToolbarSync = false; }
    }

    private static void SelectComboItem(ComboBox combo, string target)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem ci && string.Equals(ci.Content?.ToString(), target, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private void UpdateStatusBar()
    {
        if (ActiveTab is null || ActiveEditor is null) return;
        var (line, col, _, chars, _) = ActiveEditor.GetLiveStats();
        StatusLineColText.Text = $"Ln {line}, Col {col}";
        StatusCharCountText.Text = chars == 1 ? "1 character" : $"{chars:N0} characters";
        StatusZoomText.Text = $"{ActiveTab.ZoomPercent}%";
        StatusLineEndingText.Text = ActiveTab.LineEnding.ToDisplayName();
        StatusEncodingText.Text = ActiveTab.Encoding.ToDisplayName();
        StatusSaveStateText.Text = ActiveTab.IsDirty ? "Unsaved" : (ActiveTab.FilePath is not null ? "Saved" : string.Empty);
    }

    private void RebuildRecentMenu()
    {
        RecentFilesSubMenu.Items.Clear();
        var recents = App.Database.GetRecentDocuments(15);
        if (recents.Count == 0) { RecentFilesSubMenu.Items.Add(new MenuFlyoutItem { Text = "No recent documents", IsEnabled = false }); return; }
        foreach (var doc in recents)
        {
            var item = new MenuFlyoutItem { Text = doc.IsPinned ? $"★ {doc.Title}" : doc.Title };
            if (!string.IsNullOrEmpty(doc.FilePath))
            {
                string p = doc.FilePath;
                item.Click += async (_, _) => await OpenFileAsync(p);
            }
            else item.IsEnabled = false;
            RecentFilesSubMenu.Items.Add(item);
        }
    }

    // --- File Open / Smart Save / Export (.docx, .pdf, .md, .mnote, .txt) ---

    public async Task OpenFileAsync(string filePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath)) { ShowNotification($"File not found: {fullPath}", InfoBarSeverity.Warning); return; }

            var existing = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && _tabItemMap.TryGetValue(existing.TabId, out var ei))
            {
                DocumentTabs.SelectedItem = ei;
                ShowTabInActivePane(existing);
                CloseSettingsIfOpen();
                return;
            }

            var vm = await LoadTabFromDiskAsync(fullPath);

            if (_tabs.Count == 1 && ActiveTab is not null && !ActiveTab.IsDirty && ActiveTab.FilePath is null &&
                !ActiveTab.RichDocument.HasRichContent() && string.IsNullOrEmpty(ActiveTab.RichDocument.ExtractSearchablePlainText()))
            {
                var old = ActiveTab;
                if (_tabItemMap.TryGetValue(old.TabId, out var oldItem)) { DocumentTabs.TabItems.Remove(oldItem); _tabItemMap.Remove(old.TabId); }
                _tabs.Remove(old);
            }

            var tabItem = AddTabViewItem(vm);
            DocumentTabs.SelectedItem = tabItem;
            ShowTabInActivePane(vm);
            CloseSettingsIfOpen();
            RegisterDocumentInDb(vm, string.Empty, new FileInfo(fullPath).Length);
            RebuildRecentMenu();
            PersistTabSession();
        }
        catch (Exception ex) { await DialogService.ShowMessageAsync(RootGrid.XamlRoot, "Could not open file", ex.Message); }
    }

    private async Task<bool> SaveTabAsync(DocumentTabViewModel? vm, bool saveAs)
    {
        if (vm is null) return false;
        var pane = _panes.FirstOrDefault(p => ReferenceEquals(p.Tab, vm));
        if (pane is not null) vm.RichDocument = pane.Editor.FlushToDocument();

        bool hasRich = vm.RichDocument.HasRichContent();
        string? targetPath = vm.FilePath;
        if (saveAs || string.IsNullOrEmpty(targetPath))
        {
            var picked = await DialogService.PickSaveDocumentAsync(this, vm.Title, enhancedMode: hasRich);
            if (picked is null) return false;
            targetPath = picked.Path;
        }

        string ext = Path.GetExtension(targetPath).ToLowerInvariant();
        if (hasRich && ext == ".txt")
        {
            bool keepRich = await DialogService.ShowConfirmAsync(
                RootGrid.XamlRoot, "Keep formatting, shapes, tables & images?",
                "This document contains rich formatting, tables, shapes, or images that plain .txt cannot store.\n\nSave as .mnote to keep everything intact?", "Save as .mnote");
            if (keepRich) { targetPath = Path.ChangeExtension(targetPath, ".mnote"); ext = ".mnote"; }
        }

        try
        {
            string sha; long size;
            switch (ext)
            {
                case ".mnote":
                    (sha, size) = await FileRepository.SaveMnoteAsync(targetPath, vm.RichDocument);
                    break;
                case ".docx":
                    var docxBytes = DocumentExporters.ExportDocxBytes(vm.RichDocument);
                    await FileRepository.WriteAllBytesAtomicAsync(targetPath, docxBytes);
                    ShowNotification($"Exported Word document: {Path.GetFileName(targetPath)}", InfoBarSeverity.Success);
                    return true;
                case ".pdf":
                    var pdfBytes = DocumentExporters.ExportPdfBytes(vm.RichDocument);
                    await FileRepository.WriteAllBytesAtomicAsync(targetPath, pdfBytes);
                    ShowNotification($"Exported PDF document: {Path.GetFileName(targetPath)}", InfoBarSeverity.Success);
                    return true;
                case ".md":
                    var md = DocumentExporters.ExportMarkdown(vm.RichDocument);
                    sha = await FileRepository.SavePlainTextAsync(targetPath, md, TextEncodingKind.Utf8, LineEndingKind.Lf);
                    size = new FileInfo(targetPath).Length;
                    break;
                default:
                    sha = await FileRepository.SavePlainTextAsync(targetPath, vm.RichDocument.ExtractSearchablePlainText(), vm.Encoding, vm.LineEnding);
                    size = new FileInfo(targetPath).Length;
                    break;
            }

            vm.FilePath = targetPath; vm.Title = Path.GetFileName(targetPath); vm.IsDirty = false;
            App.Database.DeleteRecoverySnapshot(vm.DocumentId);
            RegisterDocumentInDb(vm, sha, size);
            SyncTabVisual(vm);
            UpdateStatusBar();
            RebuildRecentMenu();
            PersistTabSession();
            return true;
        }
        catch (Exception ex) { await DialogService.ShowMessageAsync(RootGrid.XamlRoot, "Save failed", ex.Message); return false; }
    }

    private async Task ExportWithExtensionAsync(string extension, string label)
    {
        if (ActiveTab is null || ActiveEditor is null) return;
        ActiveTab.RichDocument = ActiveEditor.FlushToDocument();
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(ActiveTab.Title),
            DefaultFileExtension = extension
        };
        picker.FileTypeChoices.Add(label, [extension]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        try
        {
            byte[] bytes = extension switch
            {
                ".docx" => DocumentExporters.ExportDocxBytes(ActiveTab.RichDocument),
                ".pdf" => DocumentExporters.ExportPdfBytes(ActiveTab.RichDocument),
                _ => System.Text.Encoding.UTF8.GetBytes(DocumentExporters.ExportMarkdown(ActiveTab.RichDocument))
            };
            await FileRepository.WriteAllBytesAtomicAsync(file.Path, bytes);
            ShowNotification($"Exported {Path.GetFileName(file.Path)} successfully.", InfoBarSeverity.Success);
        }
        catch (Exception ex) { await DialogService.ShowMessageAsync(RootGrid.XamlRoot, "Export failed", ex.Message); }
    }

    private void RegisterDocumentInDb(DocumentTabViewModel vm, string sha, long size)
    {
        App.Database.UpsertDocument(new DocumentRecord
        {
            Id = vm.DocumentId, Title = vm.Title, FilePath = vm.FilePath,
            Mode = vm.RichDocument.HasRichContent() ? DocumentMode.Enhanced : DocumentMode.PlainText,
            Encoding = vm.Encoding, LineEnding = vm.LineEnding, ContentSha256 = sha, SizeBytes = size,
            IsPinned = vm.IsPinned, PreviewText = vm.RichDocument.ExtractSearchablePlainText(),
            LastModifiedAt = DateTimeOffset.UtcNow, LastOpenedAt = DateTimeOffset.UtcNow
        });
    }

    private void PerformAutoSaveRecoveryTick()
    {
        if (!App.Settings.AutoSaveEnabled || !_hasUnsavedChangesSinceAutoSave) return;
        _hasUnsavedChangesSinceAutoSave = false;
        EmergencySaveRecovery();
        PersistTabSession();
    }

    public void EmergencySaveRecovery()
    {
        try
        {
            foreach (var p in _panes) p.Tab.RichDocument = p.Editor.FlushToDocument();
            foreach (var tab in _tabs.Where(t => t.IsDirty))
            {
                string payload = tab.SerializeForRecovery();
                App.Database.SaveRecoverySnapshot(new RecoverySnapshot
                {
                    DocumentId = tab.DocumentId, FilePath = tab.FilePath, Title = tab.Title,
                    Mode = DocumentMode.Enhanced, Encoding = tab.Encoding, LineEnding = tab.LineEnding,
                    ContentPayload = payload, ContentSha256 = MnoteSerializer.ComputeSha256Hex(payload),
                    IsDirty = true, SavedAt = DateTimeOffset.UtcNow
                });
            }
        }
        catch { }
    }

    private void PersistTabSession()
    {
        try
        {
            var entries = new List<TabSessionEntry>();
            for (int i = 0; i < DocumentTabs.TabItems.Count; i++)
                if (DocumentTabs.TabItems[i] is TabViewItem item && item.Tag is DocumentTabViewModel vm)
                    entries.Add(vm.ToSessionEntry(_windowId, i, ReferenceEquals(vm, ActiveTab)));
            App.Database.SaveTabSession(_windowId, entries);
        }
        catch { }
    }

    private void ShowNotification(string message, InfoBarSeverity severity)
    {
        NotificationBar.Message = message; NotificationBar.Severity = severity; NotificationBar.IsOpen = true;
    }

    private void CloseSettingsIfOpen()
    {
        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
            ActiveEditor?.FocusPrimaryEditor();
        }
    }

    // --- Keyboard Fallback (Backspace / Delete on selected image/shape/all, Escape) ---

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        SplitDropZone.Visibility = Visibility.Collapsed;
        if (e.Key == VirtualKey.Escape)
        {
            if (ActiveEditor?.IsFormatPainterActive == true) { ActiveEditor.ClearFormatPainter(); e.Handled = true; return; }
            if (SettingsOverlay.Visibility == Visibility.Visible) { CloseSettingsIfOpen(); e.Handled = true; return; }
            if (FindBar.Visibility == Visibility.Visible) { FindBar.Close(); e.Handled = true; return; }
        }
        if ((e.Key == VirtualKey.Back || e.Key == VirtualKey.Delete) && SettingsOverlay.Visibility != Visibility.Visible && FindBar.Visibility != Visibility.Visible)
        {
            if (ActiveEditor?.DeleteSelectedNonTextOrAll() == true)
                e.Handled = true;
        }
    }

    // --- UI Event Handlers ---

    private void OnAddTabButtonClick(TabView sender, object args) => CreateNewTab();
    private async void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args) { if (args.Tab.Tag is DocumentTabViewModel vm) await CloseTabAsync(vm); }
    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEditorEvents) return;
        if (DocumentTabs.SelectedItem is TabViewItem item && item.Tag is DocumentTabViewModel vm) { ShowTabInActivePane(vm); PersistTabSession(); }
    }
    private void OnTabItemsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args) => PersistTabSession();

    private void OnRootDragOver(object sender, DragEventArgs e) { if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy; }
    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        SplitDropZone.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        foreach (var item in (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>()) await OpenFileAsync(item.Path);
    }

    private void OnNewTabClick(object sender, RoutedEventArgs e) => CreateNewTab();
    private void OnNewWindowClick(object sender, RoutedEventArgs e) => App.CreateNewWindow(restoreSession: false).Activate();
    private async void OnOpenClick(object sender, RoutedEventArgs e) => await OpenFileViaDialogAsync();
    private void OnReopenClosedTabClick(object sender, RoutedEventArgs e) => ReopenClosedTab();
    private async void OnSaveClick(object sender, RoutedEventArgs e) => await SaveTabAsync(ActiveTab, false);
    private async void OnSaveAsClick(object sender, RoutedEventArgs e) => await SaveTabAsync(ActiveTab, true);
    private async void OnExportDocxClick(object sender, RoutedEventArgs e) => await ExportWithExtensionAsync(".docx", "Word Document (.docx)");
    private async void OnExportPdfClick(object sender, RoutedEventArgs e) => await ExportWithExtensionAsync(".pdf", "PDF Document (.pdf)");
    private async void OnExportMdClick(object sender, RoutedEventArgs e) => await ExportWithExtensionAsync(".md", "Markdown Document (.md)");
    private async void OnPrintClick(object sender, RoutedEventArgs e) => await PrintActiveAsync();
    private async void OnPropertiesClick(object sender, RoutedEventArgs e) => await ShowPropertiesDialogAsync();
    private async void OnCloseCurrentTabClick(object sender, RoutedEventArgs e) { if (ActiveTab is not null) await CloseTabAsync(ActiveTab); }
    private void OnExitClick(object sender, RoutedEventArgs e) => Application.Current.Exit();

    private void OnUndoClick(object sender, RoutedEventArgs e) => ActiveEditor?.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => ActiveEditor?.Redo();
    private void OnCutClick(object sender, RoutedEventArgs e) => ActiveEditor?.Cut();
    private void OnCopyClick(object sender, RoutedEventArgs e) => ActiveEditor?.Copy();
    private async void OnPasteClick(object sender, RoutedEventArgs e) { if (ActiveEditor is not null) await ActiveEditor.PasteAsync(); }
    private void OnDeleteSelectedClick(object sender, RoutedEventArgs e) => ActiveEditor?.DeleteSelectedNonTextOrAll();
    private void OnDuplicateBlockClick(object sender, RoutedEventArgs e) => ActiveEditor?.DuplicateActiveBlock();
    private void OnSelectAllClick(object sender, RoutedEventArgs e) => ActiveEditor?.SelectAll();
    private void OnInsertTimeDateClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertTextAtCaret(DateTime.Now.ToString("HH:mm dd-MM-yyyy"));

    private void OnFindClick(object sender, RoutedEventArgs e) => OpenFindBar(false);
    private void OnFindNextMenuClick(object sender, RoutedEventArgs e) => ExecuteFindNext();
    private void OnFindPrevMenuClick(object sender, RoutedEventArgs e) => ExecuteFindPrevious();
    private void OnReplaceClick(object sender, RoutedEventArgs e) => OpenFindBar(true);
    private async void OnGoToLineClick(object sender, RoutedEventArgs e) => await ShowGoToLineDialogAsync();

    private void OnZoomInClick(object sender, RoutedEventArgs e) => AdjustZoom(10);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => AdjustZoom(-10);
    private void OnResetZoomClick(object sender, RoutedEventArgs e) => SetZoom(100);
    private void OnGridNoneClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetGridStyle(GridOverlayStyle.None);
    private void OnGridSquareClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetGridStyle(GridOverlayStyle.Square);
    private void OnGridRuledClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetGridStyle(GridOverlayStyle.Ruled);
    private void OnGridDotsClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetGridStyle(GridOverlayStyle.Dots);
    private void OnAddSplitPaneClick(object sender, RoutedEventArgs e) => AddSplitPaneFromActiveOrNew();
    private void OnCloseActiveSplitPaneClick(object sender, RoutedEventArgs e) { if (_activePane is not null) CloseSplitPane(_activePane); }

    private async void OnToggleStatusBarClick(object sender, RoutedEventArgs e)
    {
        App.Settings.ShowStatusBar = StatusBarMenuToggle.IsChecked;
        StatusBar.Visibility = App.Settings.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
        await App.SaveSettingsAsync();
    }
    private void OnToggleWordWrapClick(object sender, RoutedEventArgs e)
    {
        if (ActiveTab is null) return;
        ActiveTab.WordWrap = WordWrapMenuToggle.IsChecked;
        ActiveEditor?.SetWordWrap(ActiveTab.WordWrap);
    }
    private void OnToggleFullScreenClick(object sender, RoutedEventArgs e) => ToggleFullScreen();
    private async void OnQuickThemeToggleClick(object sender, RoutedEventArgs e)
    {
        var next = RootGrid.ActualTheme == ElementTheme.Dark ? AppThemePreference.Light : AppThemePreference.Dark;
        App.ApplyThemeToAllWindows(next);
        await App.SaveSettingsAsync();
    }
    private async void OnThemeSystemClick(object sender, RoutedEventArgs e) { App.ApplyThemeToAllWindows(AppThemePreference.System); await App.SaveSettingsAsync(); }
    private async void OnThemeLightClick(object sender, RoutedEventArgs e) { App.ApplyThemeToAllWindows(AppThemePreference.Light); await App.SaveSettingsAsync(); }
    private async void OnThemeDarkClick(object sender, RoutedEventArgs e) { App.ApplyThemeToAllWindows(AppThemePreference.Dark); await App.SaveSettingsAsync(); }

    private void OnToolbarFontFamilyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToolbarSync || FontFamilyPicker.SelectedItem is not ComboBoxItem ci || ci.Content is not string font) return;
        ActiveEditor?.SetSelectionFontFamily(font);
    }
    private void OnToolbarFontSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToolbarSync || FontSizePicker.SelectedItem is not ComboBoxItem ci || !float.TryParse(ci.Content?.ToString(), out float sz)) return;
        ActiveEditor?.SetSelectionFontSize(sz);
    }

    private void OnBoldClick(object sender, RoutedEventArgs e) { ActiveEditor?.ToggleBold(); SyncToolbarToActiveEditor(); }
    private void OnItalicClick(object sender, RoutedEventArgs e) { ActiveEditor?.ToggleItalic(); SyncToolbarToActiveEditor(); }
    private void OnUnderlineClick(object sender, RoutedEventArgs e) { ActiveEditor?.ToggleUnderline(); SyncToolbarToActiveEditor(); }
    private void OnStrikethroughClick(object sender, RoutedEventArgs e) { ActiveEditor?.ToggleStrikethrough(); SyncToolbarToActiveEditor(); }
    private void OnClearFormattingClick(object sender, RoutedEventArgs e) { ActiveEditor?.ClearActiveFormatting(); SyncToolbarToActiveEditor(); }
    private void OnFormatPainterClick(object sender, RoutedEventArgs e) { ActiveEditor?.ToggleFormatPainter(); FormatPainterToggle.IsChecked = ActiveEditor?.IsFormatPainterActive == true; }
    private void OnAlignLeftClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveTextAlignment("Left");
    private void OnAlignCenterClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveTextAlignment("Center");
    private void OnAlignRightClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveTextAlignment("Right");
    private void OnAlignJustifyClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveTextAlignment("Justify");

    private void OnParagraphClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.Paragraph);
    private void OnTitleClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.Title);
    private void OnSubtitleClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.Subtitle);
    private void OnHeading1Click(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.Heading1);
    private void OnHeading2Click(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.Heading2);
    private void OnHeading3Click(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.Heading3);
    private void OnBulletListClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.BulletList);
    private void OnNumberedListClick(object sender, RoutedEventArgs e) => ActiveEditor?.SetActiveBlockType(MnoteBlockType.NumberedList);
    private void OnChecklistClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertChecklistBlock();
    private void OnInsertTableClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertTableBlock(3, 3);
    private async void OnInsertImageClick(object sender, RoutedEventArgs e)
    {
        var file = await DialogService.PickOpenImageAsync(this);
        if (file is null || ActiveEditor is null) return;
        try { ActiveEditor.InsertImageBytes(await File.ReadAllBytesAsync(file.Path), Path.GetExtension(file.Path)); }
        catch (Exception ex) { await DialogService.ShowMessageAsync(RootGrid.XamlRoot, "Image could not be inserted", ex.Message); }
    }
    private async void OnPasteImageClick(object sender, RoutedEventArgs e)
    {
        if (ActiveEditor is null || !await ActiveEditor.TryPasteImageFromClipboardAsync())
            ShowNotification("Clipboard does not contain an image.", InfoBarSeverity.Informational);
    }

    private void OnInsertRectClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.Rectangle);
    private void OnInsertRoundRectClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.RoundedRectangle);
    private void OnInsertEllipseClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.Ellipse);
    private void OnInsertTriangleClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.Triangle);
    private void OnInsertDiamondClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.Diamond);
    private void OnInsertArrowClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.ArrowRight);
    private void OnInsertStarClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.Star);
    private void OnInsertLineShapeClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertShapeBlock(MnoteShapeKind.Line);

    private void OnDividerSolidClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertDividerBlock(MnoteDividerStyle.Solid);
    private void OnDividerDashedClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertDividerBlock(MnoteDividerStyle.Dashed);
    private void OnDividerDottedClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertDividerBlock(MnoteDividerStyle.Dotted);
    private void OnDividerDoubleClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertDividerBlock(MnoteDividerStyle.Double);
    private void OnDividerAccentClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertDividerBlock(MnoteDividerStyle.Accent);
    private void OnPageBreakClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertPageBreakBlock();
    private void OnSpacerClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertSpacerBlock(28);
    private void OnCalloutInfoClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertCalloutBlock(MnoteCalloutKind.Info);
    private void OnCalloutTipClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertCalloutBlock(MnoteCalloutKind.Tip);
    private void OnCalloutWarnClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertCalloutBlock(MnoteCalloutKind.Warning);
    private void OnCalloutImportantClick(object sender, RoutedEventArgs e) => ActiveEditor?.InsertCalloutBlock(MnoteCalloutKind.Important);
    private void OnQuoteClick(object sender, RoutedEventArgs e) => ActiveEditor?.AddBlock(MnoteBlockType.Quote);
    private void OnCodeBlockClick(object sender, RoutedEventArgs e) => ActiveEditor?.AddBlock(MnoteBlockType.CodeBlock);

    private void OnSettingsClick(object sender, RoutedEventArgs e) { SettingsOverlay.LoadFromAppState(); SettingsOverlay.Visibility = Visibility.Visible; }
    private void OnSettingsBackRequested(object? sender, EventArgs e) => CloseSettingsIfOpen();
    private void OnEditorPreferencesChanged(object? sender, EventArgs e) => ApplyEditorPreferences();
    private async void OnShowShortcutsClick(object sender, RoutedEventArgs e) => await new ShortcutsDialog { XamlRoot = RootGrid.XamlRoot }.ShowAsync();
    private async void OnSettingsShortcutsRequested(object? sender, EventArgs e) => await new ShortcutsDialog { XamlRoot = RootGrid.XamlRoot }.ShowAsync();
    private async void OnAboutClick(object sender, RoutedEventArgs e)
    {
        string ed = App.Paths.IsPortable ? "Portable Edition" : (App.Paths.IsPackaged ? "MSIX Edition" : "Installed Desktop (NSIS)");
        await DialogService.ShowMessageAsync(RootGrid.XamlRoot, "About MangoNotepad",
            $"MangoNotepad {MangoNotepad.Core.Cloud.UpdateService.CurrentVersion} ({ed})\nby NaroTech Studio\n\n" +
            "Unified Windows 11 Notepad with rich formatting, styled tables, draggable images & shapes, gridlines, split panes (up to 3), .docx/.pdf/.md export, SQLite recovery, and NaroSpace OAuth 2.0 PKCE.\n\nData: {App.Paths.DataRoot}");
    }

    private async Task OpenFileViaDialogAsync() { var f = await DialogService.PickOpenDocumentAsync(this); if (f is not null) await OpenFileAsync(f.Path); }
    private async Task PrintActiveAsync() { if (ActiveTab is not null && ActiveEditor is not null) await _printService.PrintTextAsync(ActiveTab.Title, ActiveEditor.GetSearchablePlainText(), App.Settings.FontFamily, 11); }
    private void OpenFindBar(bool replace) => FindBar.Open(replace, ActiveEditor?.GetSelectedText());
    private void ExecuteFindNext() { if (string.IsNullOrEmpty(FindBar.Query)) { OpenFindBar(false); return; } if (ActiveEditor?.FindNext(FindBar.Query, FindBar.MatchCase, FindBar.WrapAround, FindBar.WholeWord) != true) FindBar.ShowStatus($"Cannot find \"{FindBar.Query}\""); else FindBar.ClearStatus(); }
    private void ExecuteFindPrevious() { if (string.IsNullOrEmpty(FindBar.Query)) { OpenFindBar(false); return; } if (ActiveEditor?.FindPrevious(FindBar.Query, FindBar.MatchCase, FindBar.WrapAround, FindBar.WholeWord) != true) FindBar.ShowStatus($"Cannot find \"{FindBar.Query}\""); else FindBar.ClearStatus(); }
    private void OnFindNextRequested(object? sender, FindReplaceRequestEventArgs e) => ExecuteFindNext();
    private void OnFindPreviousRequested(object? sender, FindReplaceRequestEventArgs e) => ExecuteFindPrevious();
    private void OnFindBarClosed(object? sender, EventArgs e) => ActiveEditor?.FocusPrimaryEditor();
    private void OnReplaceRequested(object? sender, FindReplaceRequestEventArgs e) { if (!string.IsNullOrEmpty(e.Query)) ActiveEditor?.ReplaceCurrentAndFindNext(e.Query, e.Replacement, e.MatchCase, e.WrapAround, e.WholeWord); }
    private void OnReplaceAllRequested(object? sender, FindReplaceRequestEventArgs e) { if (string.IsNullOrEmpty(e.Query)) return; int c = ActiveEditor?.ReplaceAll(e.Query, e.Replacement, e.MatchCase, e.WholeWord) ?? 0; FindBar.ShowStatus(c > 0 ? $"Replaced {c} occurrence(s)." : $"Cannot find \"{e.Query}\""); }

    private async Task ShowGoToLineDialogAsync()
    {
        if (ActiveEditor is null) return;
        var (line, _, total, _, _) = ActiveEditor.GetLiveStats();
        var d = new GoToLineDialog(line, total) { XamlRoot = RootGrid.XamlRoot };
        if (await d.ShowAsync() == ContentDialogResult.Primary) ActiveEditor.GoToLine(d.SelectedLine);
    }

    private async Task ShowPropertiesDialogAsync()
    {
        if (ActiveTab is null || ActiveEditor is null) return;
        var (_, _, lines, chars, words) = ActiveEditor.GetLiveStats();
        await DialogService.ShowMessageAsync(RootGrid.XamlRoot, "Document properties",
            $"Title: {ActiveTab.Title}\nLocation: {ActiveTab.FilePath ?? "(Unsaved)"}\nEncoding: {ActiveTab.Encoding.ToDisplayName()}\nLine ending: {ActiveTab.LineEnding.ToDisplayName()}\nLines: {lines:N0}\nWords: {words:N0}\nCharacters: {chars:N0}");
    }

    private void AdjustZoom(int delta) { if (ActiveTab is not null) SetZoom(ActiveTab.ZoomPercent + delta); }
    private void SetZoom(int zoom) { if (ActiveTab is null || ActiveEditor is null) return; ActiveTab.ZoomPercent = Math.Clamp(zoom, 50, 400); ActiveEditor.SetZoom(ActiveTab.ZoomPercent); UpdateStatusBar(); }

    private void ToggleFullScreen()
    {
        try
        {
            var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(this)));
            _isFullScreen = !_isFullScreen;
            appWindow.SetPresenter(_isFullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        }
        catch { }
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosingConfirmed) return;
        App.Settings.WindowWidth = sender.Size.Width;
        App.Settings.WindowHeight = sender.Size.Height;
        EmergencySaveRecovery();
        PersistTabSession();

        if (!App.Settings.RestorePreviousSession && App.Settings.ConfirmCloseUnsaved && _tabs.Any(t => t.IsDirty))
        {
            args.Cancel = true;
            foreach (var dirty in _tabs.Where(t => t.IsDirty).ToList())
            {
                var choice = await DialogService.ShowUnsavedChangesDialogAsync(RootGrid.XamlRoot, dirty.Title);
                if (choice == UnsavedChoice.Cancel) return;
                if (choice == UnsavedChoice.Save && !await SaveTabAsync(dirty, false)) return;
            }
            _isClosingConfirmed = true;
            Close();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _autoSaveTimer.Stop();
        EmergencySaveRecovery();
        PersistTabSession();
    }
}
