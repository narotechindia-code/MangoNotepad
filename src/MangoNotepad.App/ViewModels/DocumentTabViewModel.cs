using CommunityToolkit.Mvvm.ComponentModel;
using MangoNotepad.Core.Formats;
using MangoNotepad.Core.Models;

namespace MangoNotepad.App.ViewModels;

public sealed partial class DocumentTabViewModel : ObservableObject
{
    public string TabId { get; init; } = Guid.NewGuid().ToString("N");
    public string DocumentId { get; set; } = Guid.NewGuid().ToString("N");

    [ObservableProperty]
    private string _title = "Untitled";

    [ObservableProperty]
    private string? _filePath;

    [ObservableProperty]
    private DocumentMode _mode = DocumentMode.PlainText;

    [ObservableProperty]
    private string _plainText = string.Empty;

    [ObservableProperty]
    private MnoteDocument _richDocument = new();

    [ObservableProperty]
    private TextEncodingKind _encoding = TextEncodingKind.Utf8;

    [ObservableProperty]
    private LineEndingKind _lineEnding = LineEndingKind.CrLf;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private int _caretIndex;

    [ObservableProperty]
    private int _selectionLength;

    [ObservableProperty]
    private double _scrollOffset;

    [ObservableProperty]
    private int _zoomPercent = 100;

    [ObservableProperty]
    private bool _wordWrap = true;

    [ObservableProperty]
    private TextStats _stats = new(1, 1, 1, 0, 0, 0);

    public bool IsEnhanced => Mode == DocumentMode.Enhanced;
    public bool IsPlainText => Mode == DocumentMode.PlainText;
    public string DisplayHeader => IsDirty ? $"• {Title}" : Title;
    public string ModeLabel => IsEnhanced ? "Rich (.mnote)" : "Plain Text";

    // Plain-text independent undo/redo history (supplements native TextBox undo so switching tabs never loses history!)
    private readonly Stack<string> _undoStack = new();
    private readonly Stack<string> _redoStack = new();
    private bool _suppressHistory;

    public bool CanUndoText => _undoStack.Count > 0;
    public bool CanRedoText => _redoStack.Count > 0;

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(DisplayHeader));
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(DisplayHeader));
    partial void OnModeChanged(DocumentMode value)
    {
        OnPropertyChanged(nameof(IsEnhanced));
        OnPropertyChanged(nameof(IsPlainText));
        OnPropertyChanged(nameof(ModeLabel));
    }

    public void RecordTextChange(string previousText, string newText)
    {
        if (_suppressHistory || previousText == newText) return;
        // Ignore internal WinUI TextBox line-ending normalization (\r vs \n vs \r\n) on freshly opened files
        if (string.Equals(
                previousText.Replace("\r\n", "\n").Replace('\r', '\n'),
                newText.Replace("\r\n", "\n").Replace('\r', '\n'),
                StringComparison.Ordinal))
        {
            PlainText = newText;
            return;
        }
        _undoStack.Push(previousText);
        if (_undoStack.Count > 100)
        {
            var trimmed = _undoStack.Take(80).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in trimmed) _undoStack.Push(item);
        }
        _redoStack.Clear();
        PlainText = newText;
        IsDirty = true;
        UpdateStats();
    }

    public string? UndoPlainText()
    {
        if (_undoStack.Count == 0) return null;
        _suppressHistory = true;
        try
        {
            _redoStack.Push(PlainText);
            PlainText = _undoStack.Pop();
            IsDirty = true;
            UpdateStats();
            return PlainText;
        }
        finally
        {
            _suppressHistory = false;
        }
    }

    public string? RedoPlainText()
    {
        if (_redoStack.Count == 0) return null;
        _suppressHistory = true;
        try
        {
            _undoStack.Push(PlainText);
            PlainText = _redoStack.Pop();
            IsDirty = true;
            UpdateStats();
            return PlainText;
        }
        finally
        {
            _suppressHistory = false;
        }
    }

    public void ResetHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    public void UpdateStats()
    {
        string text = Mode == DocumentMode.Enhanced
            ? RichDocument.ExtractSearchablePlainText()
            : PlainText;
        Stats = PlainTextMetrics.Compute(text, CaretIndex);
    }

    public string SerializeForRecovery()
    {
        return Mode == DocumentMode.Enhanced
            ? MnoteSerializer.SerializeForRecovery(RichDocument)
            : PlainText;
    }

    public TabSessionEntry ToSessionEntry(string windowId, int tabOrder, bool isActive) => new()
    {
        TabId = TabId,
        WindowId = windowId,
        DocumentId = DocumentId,
        Title = Title,
        FilePath = FilePath,
        Mode = Mode,
        Encoding = Encoding,
        LineEnding = LineEnding,
        TabOrder = tabOrder,
        IsActive = isActive,
        IsDirty = IsDirty,
        CaretIndex = CaretIndex,
        SelectionLength = SelectionLength,
        ScrollOffset = ScrollOffset,
        ZoomPercent = ZoomPercent,
        WordWrap = WordWrap,
        UpdatedAt = DateTimeOffset.UtcNow
    };
}
