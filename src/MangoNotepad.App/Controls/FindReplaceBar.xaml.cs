using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace MangoNotepad.App.Controls;

public sealed class FindReplaceRequestEventArgs : EventArgs
{
    public string Query { get; init; } = string.Empty;
    public string Replacement { get; init; } = string.Empty;
    public bool MatchCase { get; init; }
    public bool WrapAround { get; init; }
    public bool WholeWord { get; init; }
}

public sealed partial class FindReplaceBar : UserControl
{
    public event EventHandler<FindReplaceRequestEventArgs>? FindNextRequested;
    public event EventHandler<FindReplaceRequestEventArgs>? FindPreviousRequested;
    public event EventHandler<FindReplaceRequestEventArgs>? ReplaceRequested;
    public event EventHandler<FindReplaceRequestEventArgs>? ReplaceAllRequested;
    public event EventHandler? CloseRequested;

    public string Query => FindBox.Text;
    public string Replacement => ReplaceBox.Text;
    public bool MatchCase => MatchCaseCheck.IsChecked == true;
    public bool WrapAround => WrapAroundCheck.IsChecked == true;
    public bool WholeWord => WholeWordCheck.IsChecked == true;

    public FindReplaceBar()
    {
        InitializeComponent();
    }

    public void Open(bool showReplace, string? initialQuery = null)
    {
        Visibility = Visibility.Visible;
        SetReplaceExpanded(showReplace);
        if (!string.IsNullOrEmpty(initialQuery) && !initialQuery.Contains('\n') && !initialQuery.Contains('\r'))
        {
            FindBox.Text = initialQuery;
        }
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
        ClearStatus();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        ClearStatus();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    public void ClearStatus()
    {
        StatusText.Text = string.Empty;
        StatusText.Visibility = Visibility.Collapsed;
    }

    private void SetReplaceExpanded(bool expanded)
    {
        ExpandReplaceToggle.IsChecked = expanded;
        ReplaceRow.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ExpandIcon.Glyph = expanded ? "\uE70D" : "\uE76C";
    }

    private FindReplaceRequestEventArgs BuildArgs() => new()
    {
        Query = FindBox.Text,
        Replacement = ReplaceBox.Text,
        MatchCase = MatchCase,
        WrapAround = WrapAround,
        WholeWord = WholeWord
    };

    private void OnExpandReplaceClick(object sender, RoutedEventArgs e)
    {
        SetReplaceExpanded(ExpandReplaceToggle.IsChecked == true);
    }

    private void OnFindNextClick(object sender, RoutedEventArgs e) =>
        FindNextRequested?.Invoke(this, BuildArgs());

    private void OnFindPreviousClick(object sender, RoutedEventArgs e) =>
        FindPreviousRequested?.Invoke(this, BuildArgs());

    private void OnReplaceClick(object sender, RoutedEventArgs e) =>
        ReplaceRequested?.Invoke(this, BuildArgs());

    private void OnReplaceAllClick(object sender, RoutedEventArgs e) =>
        ReplaceAllRequested?.Invoke(this, BuildArgs());

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => ClearStatus();

    private void OnFindBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (shift)
                FindPreviousRequested?.Invoke(this, BuildArgs());
            else
                FindNextRequested?.Invoke(this, BuildArgs());
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnReplaceBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ReplaceRequested?.Invoke(this, BuildArgs());
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
