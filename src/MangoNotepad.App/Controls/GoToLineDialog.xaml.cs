using Microsoft.UI.Xaml.Controls;

namespace MangoNotepad.App.Controls;

public sealed partial class GoToLineDialog : ContentDialog
{
    public int SelectedLine => Math.Max(1, (int)Math.Round(double.IsNaN(LineNumberBox.Value) ? 1 : LineNumberBox.Value));

    public GoToLineDialog(int currentLine, int totalLines)
    {
        InitializeComponent();
        LineNumberBox.Maximum = Math.Max(1, totalLines);
        LineNumberBox.Value = Math.Clamp(currentLine, 1, Math.Max(1, totalLines));
        HintText.Text = $"Line number (1 – {Math.Max(1, totalLines)}):";
    }
}
