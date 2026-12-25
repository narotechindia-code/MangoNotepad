using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MangoNotepad.App.Services;

public static class ColorPaletteHelper
{
    public static readonly (string Name, string Hex)[] Swatches =
    [
        ("Default", ""),
        ("Black", "#141414"),
        ("White", "#FFFFFF"),
        ("Gray", "#707070"),
        ("Light Gray", "#E8E8E8"),
        ("Mango", "#FF6A00"),
        ("Amber", "#F59E0B"),
        ("Red", "#DC2626"),
        ("Rose", "#EC4899"),
        ("Purple", "#7C3AED"),
        ("Blue", "#2563EB"),
        ("Teal", "#0D9488"),
        ("Green", "#16A34A"),
        ("Soft Yellow", "#FEF08A"),
        ("Soft Blue", "#DBEAFE"),
        ("Soft Green", "#DCFCE7"),
        ("Soft Orange", "#FFEDD5"),
        ("Dark Slate", "#27303F")
    ];

    public static Color? ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        string s = hex.Trim().TrimStart('#');
        try
        {
            if (s.Length == 6)
            {
                return Color.FromArgb(255,
                    Convert.ToByte(s[..2], 16),
                    Convert.ToByte(s.Substring(2, 2), 16),
                    Convert.ToByte(s.Substring(4, 2), 16));
            }
            if (s.Length == 8)
            {
                return Color.FromArgb(
                    Convert.ToByte(s[..2], 16),
                    Convert.ToByte(s.Substring(2, 2), 16),
                    Convert.ToByte(s.Substring(4, 2), 16),
                    Convert.ToByte(s.Substring(6, 2), 16));
            }
        }
        catch { }
        return null;
    }

    public static Brush ToBrushOrTransparent(string? hex)
    {
        var c = ParseHex(hex);
        return c.HasValue ? new SolidColorBrush(c.Value) : new SolidColorBrush(Colors.Transparent);
    }

    public static Flyout BuildColorPickerFlyout(Action<string?> onPicked, string title = "Choose color")
    {
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
        var panel = new StackPanel { Spacing = 8, Padding = new Thickness(4) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        const int cols = 6;
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        int rows = (int)Math.Ceiling(Swatches.Length / (double)cols);
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < Swatches.Length; i++)
        {
            var (name, hex) = Swatches[i];
            var btn = new Button
            {
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(110, 128, 128, 128)),
                Background = string.IsNullOrEmpty(hex) ? new SolidColorBrush(Colors.Transparent) : ToBrushOrTransparent(hex),
                Content = string.IsNullOrEmpty(hex) ? new FontIcon { Glyph = "\uE711", FontSize = 10 } : null
            };
            ToolTipService.SetToolTip(btn, name);
            string? captured = string.IsNullOrEmpty(hex) ? null : hex;
            btn.Click += (_, _) =>
            {
                onPicked(captured);
                flyout.Hide();
            };
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            grid.Children.Add(btn);
        }

        panel.Children.Add(grid);
        flyout.Content = panel;
        return flyout;
    }
}
