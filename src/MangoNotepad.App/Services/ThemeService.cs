using MangoNotepad.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WinRT.Interop;

namespace MangoNotepad.App.Services;

public sealed class ThemeService
{
    public static void ApplyMicaBackdrop(Window window)
    {
        try
        {
            if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            {
                window.SystemBackdrop = new MicaBackdrop
                {
                    Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base
                };
            }
            else if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            {
                window.SystemBackdrop = new DesktopAcrylicBackdrop();
            }
        }
        catch
        {
            // Keep graceful fallback surface if Mica is unsupported
        }
    }

    public static void ApplyTheme(Window window, FrameworkElement rootElement, AppThemePreference preference)
    {
        var requested = preference switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        rootElement.RequestedTheme = requested;
        UpdateTitleBarButtons(window, rootElement.ActualTheme);
    }

    public static void UpdateTitleBarButtons(Window window, ElementTheme actualTheme)
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            Microsoft.UI.WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);

            if (!AppWindowTitleBar.IsCustomizationSupported()) return;

            var titleBar = appWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

            bool isDark = actualTheme == ElementTheme.Dark;
            titleBar.ButtonForegroundColor = isDark ? Color.FromArgb(255, 240, 240, 240) : Color.FromArgb(255, 28, 28, 28);
            titleBar.ButtonInactiveForegroundColor = isDark ? Color.FromArgb(255, 140, 140, 140) : Color.FromArgb(255, 120, 120, 120);
            titleBar.ButtonHoverBackgroundColor = isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            titleBar.ButtonHoverForegroundColor = isDark ? Colors.White : Colors.Black;
            titleBar.ButtonPressedBackgroundColor = isDark ? Color.FromArgb(45, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = isDark ? Colors.White : Colors.Black;
        }
        catch
        {
            // Ignore on environments where AppWindowTitleBar customization is unavailable
        }
    }

    public static void ApplyEditorSurface(Panel editorHost, ElementTheme actualTheme)
    {
        // Calm, solid Windows 11 Notepad sheet color so typing/focus/idle never shifts background color
        bool isDark = actualTheme == ElementTheme.Dark;
        editorHost.Background = new SolidColorBrush(
            isDark
                ? Color.FromArgb(255, 39, 39, 39)   // Official Windows 11 Dark Notepad canvas (#272727)
                : Color.FromArgb(255, 255, 255, 255) // Official Windows 11 Light Notepad canvas (#FFFFFF)
        );
    }

    public static void SetWindowIcon(Window window)
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(window);
            Microsoft.UI.WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "MangoNotepad.ico");
            if (File.Exists(iconPath))
            {
                appWindow.SetIcon(iconPath);
            }
        }
        catch { }
    }
}
