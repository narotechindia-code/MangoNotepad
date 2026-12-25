using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MangoNotepad.App.Controls;

public sealed partial class ShortcutsDialog : ContentDialog
{
    public ShortcutsDialog()
    {
        InitializeComponent();
        BuildList();
    }

    private void BuildList()
    {
        var sections = new (string Header, (string Keys, string Desc)[] Items)[]
        {
            ("File & Tabs", [
                ("Ctrl + T / Ctrl + N", "New tab"),
                ("Ctrl + Shift + N", "New window"),
                ("Ctrl + W", "Close current tab"),
                ("Ctrl + Shift + T", "Reopen recently closed tab"),
                ("Ctrl + Tab / Ctrl + Shift + Tab", "Next / previous tab"),
                ("Ctrl + 1 – 8 / Ctrl + 9", "Switch to tab 1–8 / last tab"),
                ("Ctrl + Shift + \\", "Open split pane (up to 3 side-by-side)"),
                ("Ctrl + O", "Open document"),
                ("Ctrl + S / Ctrl + Shift + S", "Save / Save As (.mnote, .docx, .pdf, .md, .txt)"),
                ("Ctrl + P", "Print"),
                ("Alt + F4", "Exit MangoNotepad")
            ]),
            ("Editing & Objects", [
                ("Ctrl + Z / Ctrl + Y", "Undo / Redo"),
                ("Ctrl + X / C / V", "Cut / Copy / Paste (images paste once, centered)"),
                ("Ctrl + A", "Select all (text, images, shapes & blocks)"),
                ("Backspace / Delete", "Delete selected image, shape, divider or all"),
                ("Ctrl + D", "Duplicate active block"),
                ("Ctrl + Enter", "Insert page break"),
                ("F5", "Insert date and time")
            ]),
            ("Search & View", [
                ("Ctrl + F / Ctrl + H", "Find / Replace"),
                ("F3 / Shift + F3", "Find next / previous"),
                ("Ctrl + G", "Go to line"),
                ("Ctrl + Plus / Minus / 0", "Zoom in / out / reset (100%)"),
                ("F11", "Toggle full screen"),
                ("Alt + Enter", "Document properties")
            ]),
            ("Formatting", [
                ("Ctrl + B / I / U", "Bold / Italic / Underline"),
                ("Ctrl + Shift + X", "Strikethrough"),
                ("Ctrl + \\", "Clear formatting"),
                ("Ctrl + L / E / R", "Align left / center / right")
            ])
        };

        foreach (var (header, items) in sections)
        {
            ShortcutsPanel.Children.Add(new TextBlock
            {
                Text = header,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Margin = new Thickness(0, 4, 0, 2)
            });

            var table = new StackPanel { Spacing = 4 };
            foreach (var (keys, desc) in items)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var keyBorder = new Border
                {
                    Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                    BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                keyBorder.Child = new TextBlock
                {
                    Text = keys,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 11.5
                };

                var descBlock = new TextBlock
                {
                    Text = desc,
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                };

                Grid.SetColumn(keyBorder, 0);
                Grid.SetColumn(descBlock, 1);
                row.Children.Add(keyBorder);
                row.Children.Add(descBlock);
                table.Children.Add(row);
            }
            ShortcutsPanel.Children.Add(table);
        }
    }
}
