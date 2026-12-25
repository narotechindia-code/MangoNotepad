using System.Runtime.InteropServices.WindowsRuntime;
using MangoNotepad.App.Services;
using MangoNotepad.Core.Formats;
using MangoNotepad.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace MangoNotepad.App.Controls;

public sealed class CapturedTextStyle
{
    public string? FontFamily { get; init; }
    public float FontSize { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strikethrough { get; init; }
    public string? TextColorHex { get; init; }
    public string? HighlightHex { get; init; }
    public string? TextAlign { get; init; }
}

/// <summary>
/// Unified native WinUI 3 MangoNotepad editor.
/// Supports instant plain typing, full RTF formatting, font selection, colors, alignment,
/// styled tables, interactive checklists, visually draggable & resizable images,
/// customizable vector shapes (fill, stroke, opacity, shadow, rotation), dividers,
/// page breaks, callouts, quotes, code blocks, gridlines, and Format Painter (text + tables).
/// </summary>
public sealed partial class RichDocumentEditor : UserControl
{
    private MnoteDocument _document = new();
    private readonly Dictionary<string, RichEditBox> _richBoxes = new();
    private readonly Dictionary<string, string> _lastKnownText = new();
    private readonly Dictionary<string, Border> _blockSelectionBorders = new();
    private readonly Stack<MnoteDocument> _undoStack = new();
    private readonly Stack<MnoteDocument> _redoStack = new();

    private RichEditBox? _activeRichBox;
    private string? _activeBlockId;
    private bool _isRendering;
    private bool _allBlocksSelected;
    private int _zoomPercent = 100;
    private string _fontFamily = "Segoe UI Variable Text";
    private bool _spellCheckEnabled = true;

    // Format Painter state (shared via static or instance)
    private CapturedTextStyle? _painterTextStyle;
    private MnoteTableStyle? _painterTableStyle;

    public event EventHandler? DocumentChanged;
    public event EventHandler? ActiveSelectionChanged;
    public event EventHandler? FormatPainterStateChanged;
    public event EventHandler? EditorGotFocus;

    public MnoteDocument CurrentDocument => _document;
    public bool IsFormatPainterActive => _painterTextStyle is not null || _painterTableStyle is not null;
    public GridOverlayStyle GridStyle => _document.GridStyle;
    public bool CanUndo => _undoStack.Count > 0 || (_activeRichBox?.Document.CanUndo() ?? false);
    public bool CanRedo => _redoStack.Count > 0 || (_activeRichBox?.Document.CanRedo() ?? false);

    public RichDocumentEditor()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => DrawGridOverlay();
        LoadDocument(new MnoteDocument());
    }

    public void LoadDocument(MnoteDocument document)
    {
        _document = document;
        EnsureTrailingParagraph();
        _undoStack.Clear();
        _redoStack.Clear();
        _allBlocksSelected = false;
        RenderAllBlocks();
        DrawGridOverlay();
    }

    public void SetZoom(int zoomPercent)
    {
        _zoomPercent = Math.Clamp(zoomPercent, 50, 400);
        double scale = _zoomPercent / 100.0;
        foreach (var block in _document.Blocks)
        {
            if (_richBoxes.TryGetValue(block.Id, out var box))
                box.FontSize = GetBaseFontSize(block) * scale;
        }
    }

    public void SetEditorPreferences(string fontFamily, bool spellCheckEnabled)
    {
        if (!string.IsNullOrWhiteSpace(fontFamily))
            _fontFamily = fontFamily;
        _spellCheckEnabled = spellCheckEnabled;
        foreach (var box in _richBoxes.Values)
            box.IsSpellCheckEnabled = spellCheckEnabled;
    }

    public void SetGridStyle(GridOverlayStyle style)
    {
        _document.GridStyle = style;
        DrawGridOverlay();
        NotifyChanged();
    }

    public void SetWordWrap(bool wrap)
    {
        var mode = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        foreach (var box in _richBoxes.Values)
            box.TextWrapping = mode;
    }

    // --- Gridlines Background Canvas ---

    private void OnGridCanvasSizeChanged(object sender, SizeChangedEventArgs e) => DrawGridOverlay();
    private void OnScrollerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => DrawGridOverlay();

    public void DrawGridOverlay()
    {
        GridOverlayCanvas.Children.Clear();
        if (_document.GridStyle == GridOverlayStyle.None) return;

        double w = GridOverlayCanvas.ActualWidth;
        double h = GridOverlayCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;

        bool isDark = ActualTheme == ElementTheme.Dark;
        var strokeColor = isDark
            ? Color.FromArgb(28, 255, 255, 255)
            : Color.FromArgb(26, 0, 0, 0);
        var strokeBrush = new SolidColorBrush(strokeColor);

        double step = 28;
        double offsetY = EditorScroller.VerticalOffset % step;

        if (_document.GridStyle is GridOverlayStyle.Square or GridOverlayStyle.Ruled)
        {
            for (double y = -offsetY; y < h; y += step)
            {
                GridOverlayCanvas.Children.Add(new Line
                {
                    X1 = 0, Y1 = y, X2 = w, Y2 = y,
                    Stroke = strokeBrush, StrokeThickness = 1
                });
            }
        }

        if (_document.GridStyle == GridOverlayStyle.Square)
        {
            for (double x = 0; x < w; x += step)
            {
                GridOverlayCanvas.Children.Add(new Line
                {
                    X1 = x, Y1 = 0, X2 = x, Y2 = h,
                    Stroke = strokeBrush, StrokeThickness = 1
                });
            }
        }
        else if (_document.GridStyle == GridOverlayStyle.Dots)
        {
            var dotBrush = new SolidColorBrush(isDark
                ? Color.FromArgb(46, 255, 255, 255)
                : Color.FromArgb(42, 0, 0, 0));
            for (double y = -offsetY; y < h; y += step)
            {
                for (double x = 14; x < w; x += step)
                {
                    var dot = new Ellipse { Width = 2.5, Height = 2.5, Fill = dotBrush };
                    Canvas.SetLeft(dot, x);
                    Canvas.SetTop(dot, y);
                    GridOverlayCanvas.Children.Add(dot);
                }
            }
        }
    }

    // --- Persistence & History ---

    public MnoteDocument FlushToDocument()
    {
        foreach (var block in _document.Blocks)
        {
            if (_richBoxes.TryGetValue(block.Id, out var box))
            {
                box.Document.GetText(TextGetOptions.FormatRtf, out string rtf);
                box.Document.GetText(TextGetOptions.UseLf, out string plain);
                block.RtfContent = rtf;
                block.PlainText = plain.TrimEnd('\r', '\n');
            }
        }
        _document.ModifiedAt = DateTimeOffset.UtcNow;
        return _document;
    }

    public void PushUndoSnapshot()
    {
        FlushToDocument();
        _undoStack.Push(_document.CloneMetadataAndStructure());
        if (_undoStack.Count > 40)
        {
            var trimmed = _undoStack.Take(30).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in trimmed) _undoStack.Push(item);
        }
        _redoStack.Clear();
    }

    public void Undo()
    {
        if (_activeRichBox is not null && _activeRichBox.Document.CanUndo())
        {
            _activeRichBox.Document.Undo();
            NotifyChanged();
            return;
        }
        if (_undoStack.Count == 0) return;
        FlushToDocument();
        _redoStack.Push(_document.CloneMetadataAndStructure());
        _document = _undoStack.Pop();
        RenderAllBlocks();
        NotifyChanged();
    }

    public void Redo()
    {
        if (_activeRichBox is not null && _activeRichBox.Document.CanRedo())
        {
            _activeRichBox.Document.Redo();
            NotifyChanged();
            return;
        }
        if (_redoStack.Count == 0) return;
        FlushToDocument();
        _undoStack.Push(_document.CloneMetadataAndStructure());
        _document = _redoStack.Pop();
        RenderAllBlocks();
        NotifyChanged();
    }

    // --- Selection, Clipboard, Delete/Backspace ---

    public void Cut() => _activeRichBox?.Document.Selection.Cut();

    public void Copy()
    {
        if (_allBlocksSelected)
        {
            var dp = new DataPackage();
            dp.SetText(GetSearchablePlainText());
            Clipboard.SetContent(dp);
            return;
        }
        _activeRichBox?.Document.Selection.Copy();
    }

    public void SelectAll()
    {
        _allBlocksSelected = true;
        foreach (var kv in _richBoxes)
        {
            kv.Value.Document.GetText(TextGetOptions.None, out string t);
            kv.Value.Document.Selection.SetRange(0, t.Length);
        }
        UpdateSelectionHighlights();
    }

    public bool DeleteSelectedNonTextOrAll()
    {
        if (_allBlocksSelected)
        {
            PushUndoSnapshot();
            _document.Blocks.Clear();
            EnsureTrailingParagraph();
            _allBlocksSelected = false;
            RenderAllBlocks();
            FocusPrimaryEditor();
            NotifyChanged();
            return true;
        }

        var block = GetActiveBlock();
        if (block is not null && block.Type is MnoteBlockType.Image or MnoteBlockType.Shape or MnoteBlockType.Divider or MnoteBlockType.PageBreak or MnoteBlockType.Spacer)
        {
            DeleteBlock(block.Id);
            return true;
        }
        return false;
    }

    public async Task PasteAsync()
    {
        if (await TryPasteImageFromClipboardAsync())
            return;
        _activeRichBox?.Document.Selection.Paste(0);
        NotifyChanged();
    }

    public async Task<bool> TryPasteImageFromClipboardAsync()
    {
        try
        {
            var data = Clipboard.GetContent();
            if (!data.Contains(StandardDataFormats.Bitmap))
                return false;

            var streamRef = await data.GetBitmapAsync();
            using var randomStream = await streamRef.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(randomStream);
            var pixelData = await decoder.GetPixelDataAsync();

            using var pngStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, pngStream);
            encoder.SetPixelData(
                decoder.BitmapPixelFormat,
                decoder.BitmapAlphaMode,
                decoder.PixelWidth,
                decoder.PixelHeight,
                decoder.DpiX,
                decoder.DpiY,
                pixelData.DetachPixelData());
            await encoder.FlushAsync();

            byte[] pngBytes = new byte[pngStream.Size];
            pngStream.Seek(0);
            await pngStream.ReadAsync(pngBytes.AsBuffer(), (uint)pngStream.Size, InputStreamOptions.None);

            InsertImageBytes(pngBytes, ".png");
            return true;
        }
        catch
        {
            return false;
        }
    }

    // --- Formatting Actions ---

    public void ToggleBold()
    {
        if (!TryGetActiveSelection(out var sel)) return;
        sel.CharacterFormat.Bold = sel.CharacterFormat.Bold == FormatEffect.On ? FormatEffect.Off : FormatEffect.On;
        NotifyChanged();
    }

    public void ToggleItalic()
    {
        if (!TryGetActiveSelection(out var sel)) return;
        sel.CharacterFormat.Italic = sel.CharacterFormat.Italic == FormatEffect.On ? FormatEffect.Off : FormatEffect.On;
        NotifyChanged();
    }

    public void ToggleUnderline()
    {
        if (!TryGetActiveSelection(out var sel)) return;
        sel.CharacterFormat.Underline = sel.CharacterFormat.Underline == UnderlineType.Single
            ? UnderlineType.None
            : UnderlineType.Single;
        NotifyChanged();
    }

    public void ToggleStrikethrough()
    {
        if (!TryGetActiveSelection(out var sel)) return;
        sel.CharacterFormat.Strikethrough = sel.CharacterFormat.Strikethrough == FormatEffect.On
            ? FormatEffect.Off
            : FormatEffect.On;
        NotifyChanged();
    }

    public void AdjustSelectionFontSize(float delta)
    {
        if (!TryGetActiveSelection(out var sel)) return;
        float current = sel.CharacterFormat.Size > 0 ? sel.CharacterFormat.Size : 14f;
        sel.CharacterFormat.Size = Math.Clamp(current + delta, 8f, 72f);
        NotifyChanged();
    }

    public void SetSelectionFontFamily(string fontFamily)
    {
        if (string.IsNullOrWhiteSpace(fontFamily)) return;
        var block = GetActiveBlock();
        if (block is not null) block.FontFamily = fontFamily;
        if (TryGetActiveSelection(out var sel))
        {
            sel.CharacterFormat.Name = fontFamily;
            if (_activeRichBox is not null)
                _activeRichBox.FontFamily = new FontFamily(fontFamily);
            NotifyChanged();
        }
    }

    public void SetSelectionFontSize(float sizePt)
    {
        float clamped = Math.Clamp(sizePt, 8f, 72f);
        var block = GetActiveBlock();
        if (block is not null) block.FontSize = clamped;
        if (TryGetActiveSelection(out var sel))
        {
            sel.CharacterFormat.Size = clamped;
            NotifyChanged();
        }
    }

    public void SetSelectionTextColor(string? hex)
    {
        var block = GetActiveBlock();
        if (block is not null) block.TextColorHex = hex;
        if (!TryGetActiveSelection(out var sel)) return;
        if (string.IsNullOrEmpty(hex))
        {
            bool isDark = ActualTheme == ElementTheme.Dark;
            sel.CharacterFormat.ForegroundColor = isDark ? Colors.White : Colors.Black;
        }
        else if (ColorPaletteHelper.ParseHex(hex) is { } c)
        {
            sel.CharacterFormat.ForegroundColor = c;
        }
        NotifyChanged();
    }

    public void SetSelectionHighlightColor(string? hex)
    {
        var block = GetActiveBlock();
        if (block is not null) block.HighlightHex = hex;
        if (!TryGetActiveSelection(out var sel)) return;
        sel.CharacterFormat.BackgroundColor = ColorPaletteHelper.ParseHex(hex) ?? Colors.Transparent;
        NotifyChanged();
    }

    public void SetActiveTextAlignment(string align)
    {
        var block = GetActiveBlock();
        if (block is not null) block.TextAlign = align;
        if (TryGetActiveSelection(out var sel))
        {
            sel.ParagraphFormat.Alignment = align switch
            {
                "Center" => ParagraphAlignment.Center,
                "Right" => ParagraphAlignment.Right,
                "Justify" => ParagraphAlignment.Justify,
                _ => ParagraphAlignment.Left
            };
            NotifyChanged();
        }
    }

    public void ClearActiveFormatting()
    {
        if (!TryGetActiveSelection(out var sel)) return;
        sel.CharacterFormat.Bold = FormatEffect.Off;
        sel.CharacterFormat.Italic = FormatEffect.Off;
        sel.CharacterFormat.Underline = UnderlineType.None;
        sel.CharacterFormat.Strikethrough = FormatEffect.Off;
        sel.CharacterFormat.BackgroundColor = Colors.Transparent;
        bool isDark = ActualTheme == ElementTheme.Dark;
        sel.CharacterFormat.ForegroundColor = isDark ? Colors.White : Colors.Black;
        sel.CharacterFormat.Size = 14f;
        var block = GetActiveBlock();
        if (block is not null)
        {
            block.TextColorHex = null;
            block.HighlightHex = null;
            block.TextAlign = "Left";
            block.Type = MnoteBlockType.Paragraph;
        }
        sel.ParagraphFormat.Alignment = ParagraphAlignment.Left;
        NotifyChanged();
    }

    // --- Format Painter (Text & Tables) ---

    public void ToggleFormatPainter()
    {
        if (IsFormatPainterActive)
        {
            ClearFormatPainter();
            return;
        }

        var block = GetActiveBlock();
        if (block?.Type == MnoteBlockType.Table && block.Table is not null)
        {
            _painterTableStyle = (block.Table.Style ?? new MnoteTableStyle()).DeepClone();
            _painterTextStyle = null;
            FormatPainterStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_activeRichBox is not null)
        {
            var fmt = _activeRichBox.Document.Selection.CharacterFormat;
            _painterTextStyle = new CapturedTextStyle
            {
                FontFamily = fmt.Name,
                FontSize = fmt.Size > 0 ? fmt.Size : 14f,
                Bold = fmt.Bold == FormatEffect.On,
                Italic = fmt.Italic == FormatEffect.On,
                Underline = fmt.Underline == UnderlineType.Single,
                Strikethrough = fmt.Strikethrough == FormatEffect.On,
                TextColorHex = block?.TextColorHex,
                HighlightHex = block?.HighlightHex,
                TextAlign = block?.TextAlign
            };
            _painterTableStyle = null;
            FormatPainterStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ClearFormatPainter()
    {
        _painterTextStyle = null;
        _painterTableStyle = null;
        FormatPainterStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyPainterIfActive(MnoteBlock targetBlock, RichEditBox? box = null)
    {
        if (_painterTableStyle is not null && targetBlock.Type == MnoteBlockType.Table && targetBlock.Table is not null)
        {
            PushUndoSnapshot();
            targetBlock.Table.Style = _painterTableStyle.DeepClone();
            ClearFormatPainter();
            RenderAllBlocks();
            NotifyChanged();
            return;
        }

        if (_painterTextStyle is not null && box is not null)
        {
            var s = _painterTextStyle;
            var sel = box.Document.Selection;
            if (!string.IsNullOrWhiteSpace(s.FontFamily)) sel.CharacterFormat.Name = s.FontFamily;
            sel.CharacterFormat.Size = s.FontSize;
            sel.CharacterFormat.Bold = s.Bold ? FormatEffect.On : FormatEffect.Off;
            sel.CharacterFormat.Italic = s.Italic ? FormatEffect.On : FormatEffect.Off;
            sel.CharacterFormat.Underline = s.Underline ? UnderlineType.Single : UnderlineType.None;
            sel.CharacterFormat.Strikethrough = s.Strikethrough ? FormatEffect.On : FormatEffect.Off;
            if (!string.IsNullOrEmpty(s.TextColorHex) && ColorPaletteHelper.ParseHex(s.TextColorHex) is { } tc)
                sel.CharacterFormat.ForegroundColor = tc;
            if (!string.IsNullOrEmpty(s.HighlightHex) && ColorPaletteHelper.ParseHex(s.HighlightHex) is { } hc)
                sel.CharacterFormat.BackgroundColor = hc;
            targetBlock.TextAlign = s.TextAlign ?? "Left";
            targetBlock.TextColorHex = s.TextColorHex;
            targetBlock.HighlightHex = s.HighlightHex;
            ClearFormatPainter();
            NotifyChanged();
        }
    }

    // --- Insert Elements ---

    public void SetActiveBlockType(MnoteBlockType newType)
    {
        var block = GetActiveBlock();
        if (block is null || block.Type is MnoteBlockType.Checklist or MnoteBlockType.Table or MnoteBlockType.Image or MnoteBlockType.Shape or MnoteBlockType.Divider or MnoteBlockType.PageBreak)
        {
            AddBlock(newType);
            return;
        }

        PushUndoSnapshot();
        block.Type = newType;
        block.FontSize = GetBaseFontSize(block);
        RenderAllBlocks();
        NotifyChanged();
    }

    public void InsertChecklistBlock()
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock
        {
            Type = MnoteBlockType.Checklist,
            ChecklistItems = [new MnoteChecklistItem { Text = string.Empty, IsChecked = false }]
        });
    }

    public void InsertTableBlock(int rows = 3, int columns = 3)
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock
        {
            Type = MnoteBlockType.Table,
            Table = MnoteTableData.CreateDefault(rows, columns)
        });
    }

    public void InsertImageBytes(byte[] imageBytes, string extension, string caption = "")
    {
        PushUndoSnapshot();
        var asset = MnoteSerializer.AddOrReuseImageAsset(_document, imageBytes, extension);
        InsertBlockAfterActive(new MnoteBlock
        {
            Type = MnoteBlockType.Image,
            ImageAssetId = asset.AssetId,
            ImageWidth = 480,
            ImageAlignment = "Center",
            ImageCaption = caption
        });
    }

    public void InsertShapeBlock(MnoteShapeKind kind = MnoteShapeKind.RoundedRectangle)
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock
        {
            Type = MnoteBlockType.Shape,
            Shape = new MnoteShapeData
            {
                Kind = kind,
                Width = kind == MnoteShapeKind.Line ? 380 : 280,
                Height = kind == MnoteShapeKind.Line ? 24 : (kind is MnoteShapeKind.Ellipse or MnoteShapeKind.Diamond or MnoteShapeKind.Star or MnoteShapeKind.Triangle ? 150 : 110),
                Label = kind == MnoteShapeKind.Line ? string.Empty : string.Empty
            }
        });
    }

    public void InsertDividerBlock(MnoteDividerStyle style = MnoteDividerStyle.Solid)
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock
        {
            Type = MnoteBlockType.Divider,
            Divider = new MnoteDividerData
            {
                Style = style,
                ColorHex = style == MnoteDividerStyle.Accent ? "#FF6A00" : null,
                Thickness = style == MnoteDividerStyle.Accent ? 2.5 : 1.5
            }
        });
    }

    public void InsertPageBreakBlock()
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock { Type = MnoteBlockType.PageBreak });
    }

    public void InsertCalloutBlock(MnoteCalloutKind kind = MnoteCalloutKind.Info)
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock { Type = MnoteBlockType.Callout, CalloutKind = kind });
    }

    public void InsertSpacerBlock(double height = 28)
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock { Type = MnoteBlockType.Spacer, SpacerHeight = height });
    }

    public void DuplicateActiveBlock()
    {
        var block = GetActiveBlock();
        if (block is null) return;
        PushUndoSnapshot();
        var clone = block.DeepClone();
        clone.Id = Guid.NewGuid().ToString("N");
        InsertBlockAfterActive(clone);
    }

    public void AddBlock(MnoteBlockType type)
    {
        PushUndoSnapshot();
        InsertBlockAfterActive(new MnoteBlock { Type = type });
    }

    // --- Search, Stats, GoToLine ---

    public (bool Bold, bool Italic, bool Underline, bool Strikethrough, string? FontName, float FontSize, MnoteBlockType BlockType) GetActiveFormatState()
    {
        var block = GetActiveBlock();
        var bType = block?.Type ?? MnoteBlockType.Paragraph;
        if (_activeRichBox is null)
            return (false, false, false, false, _fontFamily, 14f, bType);

        var fmt = _activeRichBox.Document.Selection.CharacterFormat;
        return (
            fmt.Bold == FormatEffect.On,
            fmt.Italic == FormatEffect.On,
            fmt.Underline == UnderlineType.Single,
            fmt.Strikethrough == FormatEffect.On,
            string.IsNullOrWhiteSpace(fmt.Name) ? _fontFamily : fmt.Name,
            fmt.Size > 0 ? fmt.Size : 14f,
            bType);
    }

    public string GetSearchablePlainText()
    {
        FlushToDocument();
        return _document.ExtractSearchablePlainText();
    }

    public string GetSelectedText() => _activeRichBox?.Document.Selection.Text ?? string.Empty;

    public void FocusPrimaryEditor()
    {
        var target = _activeRichBox ?? _richBoxes.Values.FirstOrDefault();
        target?.Focus(FocusState.Programmatic);
    }

    public void InsertTextAtCaret(string text)
    {
        var target = _activeRichBox ?? _richBoxes.Values.FirstOrDefault();
        if (target is null) return;
        target.Document.Selection.TypeText(text);
        NotifyChanged();
    }

    public (int Line, int Column, int TotalLines, int Characters, int Words) GetLiveStats()
    {
        FlushToDocument();
        string full = _document.ExtractSearchablePlainText();
        int caretOffset = 0;

        if (_activeRichBox is not null && !string.IsNullOrEmpty(_activeBlockId))
        {
            foreach (var b in _document.Blocks)
            {
                if (b.Id == _activeBlockId)
                {
                    caretOffset += Math.Max(0, _activeRichBox.Document.Selection.StartPosition);
                    break;
                }
                caretOffset += (b.PlainText?.Length ?? 0) + Environment.NewLine.Length;
            }
        }

        var st = PlainTextMetrics.Compute(full, Math.Clamp(caretOffset, 0, full.Length));
        return (st.Line, st.Column, st.TotalLines, st.Characters, st.Words);
    }

    public bool GoToLine(int targetLine)
    {
        FlushToDocument();
        int currentLine = 1;
        foreach (var block in _document.Blocks)
        {
            if (!_richBoxes.TryGetValue(block.Id, out var box))
            {
                currentLine++;
                continue;
            }
            box.Document.GetText(TextGetOptions.UseLf, out string text);
            var lines = text.TrimEnd('\r', '\n').Split('\n');
            if (targetLine < currentLine + lines.Length)
            {
                int offset = 0;
                int localIdx = Math.Max(0, targetLine - currentLine);
                for (int i = 0; i < localIdx; i++) offset += lines[i].Length + 1;
                box.Focus(FocusState.Programmatic);
                box.Document.Selection.SetRange(offset, offset);
                _activeRichBox = box;
                _activeBlockId = block.Id;
                return true;
            }
            currentLine += lines.Length;
        }
        return false;
    }

    public bool FindNext(string query, bool matchCase, bool wrapAround, bool wholeWord)
    {
        if (string.IsNullOrEmpty(query)) return false;
        int startBlockIdx = _activeBlockId is null ? 0 : Math.Max(0, _document.Blocks.FindIndex(b => b.Id == _activeBlockId));

        for (int pass = 0; pass < 2; pass++)
        {
            int from = pass == 0 ? startBlockIdx : 0;
            int to = pass == 0 ? _document.Blocks.Count : (wrapAround ? startBlockIdx + 1 : 0);
            for (int i = from; i < to; i++)
            {
                var b = _document.Blocks[i];
                if (!_richBoxes.TryGetValue(b.Id, out var box)) continue;
                box.Document.GetText(TextGetOptions.UseLf, out string text);
                int searchFrom = (pass == 0 && i == startBlockIdx && ReferenceEquals(box, _activeRichBox))
                    ? Math.Max(0, box.Document.Selection.EndPosition)
                    : 0;
                var hit = PlainTextMetrics.FindNext(text, query, searchFrom, matchCase, wrapAround: false, wholeWord);
                if (hit is not null)
                {
                    box.Focus(FocusState.Programmatic);
                    box.Document.Selection.SetRange(hit.StartIndex, hit.StartIndex + hit.Length);
                    _activeRichBox = box;
                    _activeBlockId = b.Id;
                    return true;
                }
            }
            if (!wrapAround) break;
        }
        return false;
    }

    public bool FindPrevious(string query, bool matchCase, bool wrapAround, bool wholeWord)
    {
        if (string.IsNullOrEmpty(query)) return false;
        int startBlockIdx = _activeBlockId is null ? _document.Blocks.Count - 1 : Math.Max(0, _document.Blocks.FindIndex(b => b.Id == _activeBlockId));

        for (int pass = 0; pass < 2; pass++)
        {
            int from = pass == 0 ? startBlockIdx : _document.Blocks.Count - 1;
            int to = pass == 0 ? 0 : (wrapAround ? startBlockIdx : _document.Blocks.Count);
            for (int i = from; i >= to; i--)
            {
                var b = _document.Blocks[i];
                if (!_richBoxes.TryGetValue(b.Id, out var box)) continue;
                box.Document.GetText(TextGetOptions.UseLf, out string text);
                int searchFrom = (pass == 0 && i == startBlockIdx && ReferenceEquals(box, _activeRichBox))
                    ? Math.Max(0, box.Document.Selection.StartPosition)
                    : text.Length;
                var hit = PlainTextMetrics.FindPrevious(text, query, searchFrom, matchCase, wrapAround: false, wholeWord);
                if (hit is not null)
                {
                    box.Focus(FocusState.Programmatic);
                    box.Document.Selection.SetRange(hit.StartIndex, hit.StartIndex + hit.Length);
                    _activeRichBox = box;
                    _activeBlockId = b.Id;
                    return true;
                }
            }
            if (!wrapAround) break;
        }
        return false;
    }

    public bool ReplaceCurrentAndFindNext(string query, string replacement, bool matchCase, bool wrapAround, bool wholeWord)
    {
        if (_activeRichBox is not null)
        {
            var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (string.Equals(_activeRichBox.Document.Selection.Text, query, cmp))
            {
                _activeRichBox.Document.Selection.TypeText(replacement);
                NotifyChanged();
            }
        }
        return FindNext(query, matchCase, wrapAround, wholeWord);
    }

    public int ReplaceAll(string query, string replacement, bool matchCase, bool wholeWord)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        int total = 0;
        PushUndoSnapshot();
        foreach (var b in _document.Blocks)
        {
            if (!_richBoxes.TryGetValue(b.Id, out var box)) continue;
            box.Document.GetText(TextGetOptions.UseLf, out string text);
            var (updated, count) = PlainTextMetrics.ReplaceAll(text, query, replacement, matchCase, wholeWord);
            if (count > 0)
            {
                box.Document.SetText(TextSetOptions.None, updated.TrimEnd('\r', '\n'));
                total += count;
            }
        }
        if (total > 0) NotifyChanged();
        return total;
    }

    // --- Block Insertion & Selection Helpers ---

    private void InsertBlockAfterActive(MnoteBlock newBlock)
    {
        int insertIndex = _document.Blocks.Count;
        if (!string.IsNullOrEmpty(_activeBlockId))
        {
            int idx = _document.Blocks.FindIndex(b => b.Id == _activeBlockId);
            if (idx >= 0) insertIndex = idx + 1;
        }
        _document.Blocks.Insert(insertIndex, newBlock);
        _activeBlockId = newBlock.Id;

        // ALWAYS ensure an editable paragraph exists right after non-text blocks so user can type immediately!
        if (newBlock.Type is MnoteBlockType.Image or MnoteBlockType.Table or MnoteBlockType.Shape or MnoteBlockType.Divider or MnoteBlockType.PageBreak or MnoteBlockType.Spacer)
        {
            int nextIdx = insertIndex + 1;
            if (nextIdx >= _document.Blocks.Count || _document.Blocks[nextIdx].Type != MnoteBlockType.Paragraph)
            {
                _document.Blocks.Insert(nextIdx, new MnoteBlock { Type = MnoteBlockType.Paragraph });
            }
        }

        _allBlocksSelected = false;
        RenderAllBlocks();
        NotifyChanged();
    }

    private void EnsureTrailingParagraph()
    {
        if (_document.Blocks.Count == 0 ||
            _document.Blocks[^1].Type is not (MnoteBlockType.Paragraph or MnoteBlockType.Heading1 or MnoteBlockType.Heading2 or MnoteBlockType.Heading3 or MnoteBlockType.Title or MnoteBlockType.Subtitle or MnoteBlockType.Quote or MnoteBlockType.Callout or MnoteBlockType.CodeBlock or MnoteBlockType.BulletList or MnoteBlockType.NumberedList))
        {
            _document.Blocks.Add(new MnoteBlock { Type = MnoteBlockType.Paragraph });
        }
    }

    private MnoteBlock? GetActiveBlock() =>
        _activeBlockId is null
            ? _document.Blocks.FirstOrDefault()
            : _document.Blocks.FirstOrDefault(b => b.Id == _activeBlockId);

    private bool TryGetActiveSelection(out ITextSelection selection)
    {
        if (_activeRichBox is not null)
        {
            selection = _activeRichBox.Document.Selection;
            return true;
        }
        var first = _richBoxes.Values.FirstOrDefault();
        if (first is not null)
        {
            _activeRichBox = first;
            selection = first.Document.Selection;
            return true;
        }
        selection = null!;
        return false;
    }

    private void SelectNonTextBlock(MnoteBlock block)
    {
        _allBlocksSelected = false;
        _activeBlockId = block.Id;
        _activeRichBox = null;
        UpdateSelectionHighlights();
        EditorGotFocus?.Invoke(this, EventArgs.Empty);
        ActiveSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSelectionHighlights()
    {
        var accent = new SolidColorBrush(Color.FromArgb(255, 255, 106, 0));
        var none = new SolidColorBrush(Colors.Transparent);
        foreach (var (id, border) in _blockSelectionBorders)
        {
            bool selected = _allBlocksSelected || id == _activeBlockId;
            border.BorderBrush = selected ? accent : none;
            border.BorderThickness = selected ? new Thickness(1.5) : new Thickness(0);
        }
    }

    // --- Rendering ---

    private void RenderAllBlocks()
    {
        _isRendering = true;
        try
        {
            BlocksPanel.Children.Clear();
            _richBoxes.Clear();
            _lastKnownText.Clear();
            _blockSelectionBorders.Clear();

            for (int i = 0; i < _document.Blocks.Count; i++)
            {
                BlocksPanel.Children.Add(BuildBlockRow(_document.Blocks[i], i));
            }
            UpdateSelectionHighlights();
        }
        finally
        {
            _isRendering = false;
        }
    }

    private UIElement BuildBlockRow(MnoteBlock block, int index)
    {
        var outer = new Grid
        {
            ColumnSpacing = 6,
            Margin = new Thickness(0, block.Type is MnoteBlockType.Title or MnoteBlockType.Heading1 or MnoteBlockType.Heading2 ? 6 : 2, 0, 2)
        };
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement body = block.Type switch
        {
            MnoteBlockType.Checklist => BuildChecklistControl(block),
            MnoteBlockType.Table => BuildTableControl(block),
            MnoteBlockType.Image => BuildImageControl(block),
            MnoteBlockType.Shape => BuildShapeControl(block),
            MnoteBlockType.Divider => BuildDividerControl(block),
            MnoteBlockType.PageBreak => BuildPageBreakControl(block),
            MnoteBlockType.Callout => BuildCalloutControl(block),
            MnoteBlockType.Quote => BuildQuoteControl(block),
            MnoteBlockType.CodeBlock => BuildCodeBlockControl(block),
            MnoteBlockType.Spacer => BuildSpacerControl(block),
            MnoteBlockType.BulletList => BuildListTextControl(block, "•"),
            MnoteBlockType.NumberedList => BuildListTextControl(block, $"{GetNumberedListIndex(index)}."),
            _ => BuildRichTextControl(block)
        };

        Grid.SetColumn(body, 0);
        outer.Children.Add(body);

        // Subtle block options button (shows on hover for text, faint for special blocks)
        var actionsBtn = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
            MinWidth = 26,
            MinHeight = 26,
            Opacity = block.Type is MnoteBlockType.Table or MnoteBlockType.Image or MnoteBlockType.Shape or MnoteBlockType.Checklist or MnoteBlockType.Divider or MnoteBlockType.PageBreak ? 0.65 : 0.0,
            VerticalAlignment = VerticalAlignment.Top,
            Content = new FontIcon { Glyph = "\uE712", FontSize = 12 }
        };
        if (block.Type is MnoteBlockType.Paragraph or MnoteBlockType.Heading1 or MnoteBlockType.Heading2 or MnoteBlockType.Heading3 or MnoteBlockType.Title or MnoteBlockType.Subtitle)
        {
            outer.PointerEntered += (_, _) => actionsBtn.Opacity = 0.55;
            outer.PointerExited += (_, _) => actionsBtn.Opacity = 0.0;
        }

        var flyout = new MenuFlyout();
        var moveUp = new MenuFlyoutItem { Text = "Move up", Icon = new FontIcon { Glyph = "\uE70E" }, IsEnabled = index > 0 };
        moveUp.Click += (_, _) => MoveBlock(block.Id, -1);
        var moveDown = new MenuFlyoutItem { Text = "Move down", Icon = new FontIcon { Glyph = "\uE70D" }, IsEnabled = index < _document.Blocks.Count - 1 };
        moveDown.Click += (_, _) => MoveBlock(block.Id, 1);
        var dup = new MenuFlyoutItem { Text = "Duplicate block", Icon = new FontIcon { Glyph = "\uE8C8" } };
        dup.Click += (_, _) => { _activeBlockId = block.Id; DuplicateActiveBlock(); };
        var addParaBelow = new MenuFlyoutItem { Text = "Type below (new line)", Icon = new FontIcon { Glyph = "\uE710" } };
        addParaBelow.Click += (_, _) => { _activeBlockId = block.Id; AddBlock(MnoteBlockType.Paragraph); };
        var deleteItem = new MenuFlyoutItem { Text = "Delete block", Icon = new FontIcon { Glyph = "\uE74D" } };
        deleteItem.Click += (_, _) => DeleteBlock(block.Id);

        flyout.Items.Add(moveUp);
        flyout.Items.Add(moveDown);
        flyout.Items.Add(dup);
        flyout.Items.Add(addParaBelow);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(deleteItem);
        actionsBtn.Flyout = flyout;

        Grid.SetColumn(actionsBtn, 1);
        outer.Children.Add(actionsBtn);
        return outer;
    }

    private FrameworkElement BuildRichTextControl(MnoteBlock block)
    {
        double baseSize = GetBaseFontSize(block);
        var transparent = new SolidColorBrush(Colors.Transparent);
        var box = new RichEditBox
        {
            FontFamily = new FontFamily(block.FontFamily ?? _fontFamily),
            FontSize = baseSize * (_zoomPercent / 100.0),
            FontWeight = block.Type is MnoteBlockType.Title or MnoteBlockType.Heading1 or MnoteBlockType.Heading2 or MnoteBlockType.Heading3
                ? FontWeights.SemiBold : FontWeights.Normal,
            FontStyle = block.Type is MnoteBlockType.Subtitle or MnoteBlockType.Quote
                ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            IsSpellCheckEnabled = _spellCheckEnabled && block.Type != MnoteBlockType.CodeBlock,
            BorderThickness = new Thickness(0),
            BorderBrush = transparent,
            Background = transparent,
            Padding = new Thickness(2, 2, 2, 2),
            MinHeight = 28,
            PlaceholderText = block.Type switch
            {
                MnoteBlockType.Title => "Document Title",
                MnoteBlockType.Subtitle => "Subtitle",
                MnoteBlockType.Heading1 => "Heading 1",
                MnoteBlockType.Heading2 => "Heading 2",
                MnoteBlockType.Heading3 => "Heading 3",
                MnoteBlockType.Quote => "Quote…",
                MnoteBlockType.Callout => "Callout note…",
                MnoteBlockType.CodeBlock => "// Code",
                MnoteBlockType.BulletList => "List item",
                MnoteBlockType.NumberedList => "Numbered item",
                _ => string.Empty
            }
        };
        LockSteadyBackgroundResources(box);

        if (!string.IsNullOrEmpty(block.RtfContent))
        {
            try { box.Document.SetText(TextSetOptions.FormatRtf, block.RtfContent); }
            catch { box.Document.SetText(TextSetOptions.None, block.PlainText); }
        }
        else if (!string.IsNullOrEmpty(block.PlainText))
        {
            box.Document.SetText(TextSetOptions.None, block.PlainText);
        }

        if (!string.IsNullOrEmpty(block.TextAlign))
        {
            box.Document.Selection.ParagraphFormat.Alignment = block.TextAlign switch
            {
                "Center" => ParagraphAlignment.Center,
                "Right" => ParagraphAlignment.Right,
                "Justify" => ParagraphAlignment.Justify,
                _ => ParagraphAlignment.Left
            };
        }

        _lastKnownText[block.Id] = NormalizeForDirtyCheck(block.PlainText);

        box.GotFocus += (_, _) =>
        {
            _allBlocksSelected = false;
            _activeRichBox = box;
            _activeBlockId = block.Id;
            UpdateSelectionHighlights();
            if (IsFormatPainterActive)
                ApplyPainterIfActive(block, box);
            EditorGotFocus?.Invoke(this, EventArgs.Empty);
            ActiveSelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        box.SelectionChanged += (_, _) =>
        {
            if (_isRendering) return;
            _activeRichBox = box;
            _activeBlockId = block.Id;
            ActiveSelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        box.Loaded += (_, _) =>
        {
            box.Document.GetText(TextGetOptions.UseLf, out string loadedText);
            _lastKnownText[block.Id] = NormalizeForDirtyCheck(loadedText);
        };
        box.TextChanged += (_, _) =>
        {
            if (_isRendering || !box.IsLoaded) return;
            box.Document.GetText(TextGetOptions.UseLf, out string currentText);
            string normalized = NormalizeForDirtyCheck(currentText);
            if (_lastKnownText.TryGetValue(block.Id, out string? prev) &&
                string.Equals(prev, normalized, StringComparison.Ordinal))
                return;
            _lastKnownText[block.Id] = normalized;
            NotifyChanged();
        };
        box.PreviewKeyDown += (_, e) =>
        {
            var ctrl = IsKeyDown(VirtualKey.Control);
            var shift = IsKeyDown(VirtualKey.Shift);

            // Synchronous bitmap check stops RichEditBox from double-pasting!
            if (ctrl && e.Key == VirtualKey.V && !shift)
            {
                try
                {
                    if (Clipboard.GetContent().Contains(StandardDataFormats.Bitmap))
                    {
                        e.Handled = true;
                        _ = TryPasteImageFromClipboardAsync();
                        return;
                    }
                }
                catch { }
            }
            // Backspace at start of an empty paragraph right after an image/shape/divider selects/deletes it!
            if (e.Key == VirtualKey.Back && !ctrl && !shift && box.Document.Selection.StartPosition == 0 && box.Document.Selection.Length == 0)
            {
                int myIdx = _document.Blocks.FindIndex(b => b.Id == block.Id);
                if (myIdx > 0)
                {
                    var prevBlock = _document.Blocks[myIdx - 1];
                    if (prevBlock.Type is MnoteBlockType.Image or MnoteBlockType.Shape or MnoteBlockType.Divider or MnoteBlockType.PageBreak or MnoteBlockType.Spacer)
                    {
                        box.Document.GetText(TextGetOptions.UseLf, out string curr);
                        if (string.IsNullOrEmpty(NormalizeForDirtyCheck(curr)))
                        {
                            DeleteBlock(prevBlock.Id);
                            e.Handled = true;
                            return;
                        }
                        SelectNonTextBlock(prevBlock);
                        e.Handled = true;
                        return;
                    }
                }
            }
            if (ctrl && e.Key == VirtualKey.B) { ToggleBold(); e.Handled = true; }
            else if (ctrl && e.Key == VirtualKey.I) { ToggleItalic(); e.Handled = true; }
            else if (ctrl && e.Key == VirtualKey.U) { ToggleUnderline(); e.Handled = true; }
            else if (ctrl && shift && e.Key == VirtualKey.X) { ToggleStrikethrough(); e.Handled = true; }
            else if (e.Key == VirtualKey.Enter && block.Type is MnoteBlockType.BulletList or MnoteBlockType.NumberedList)
            {
                box.Document.GetText(TextGetOptions.UseLf, out string current);
                if (string.IsNullOrWhiteSpace(current)) SetActiveBlockType(MnoteBlockType.Paragraph);
                else { _activeBlockId = block.Id; AddBlock(block.Type); }
                e.Handled = true;
            }
        };

        _richBoxes[block.Id] = box;
        return box;
    }

    private FrameworkElement BuildListTextControl(MnoteBlock block, string marker)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var markerBlock = new TextBlock
        {
            Text = marker, FontSize = GetBaseFontSize(block) * (_zoomPercent / 100.0),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0), Opacity = 0.85
        };
        var editor = BuildRichTextControl(block);
        Grid.SetColumn(markerBlock, 0); Grid.SetColumn(editor, 1);
        grid.Children.Add(markerBlock); grid.Children.Add(editor);
        return grid;
    }

    private FrameworkElement BuildCalloutControl(MnoteBlock block)
    {
        var (bgHex, barHex, label) = block.CalloutKind switch
        {
            MnoteCalloutKind.Tip => ("#1A2E1A", "#22C55E", "TIP"),
            MnoteCalloutKind.Warning => ("#332614", "#F59E0B", "WARNING"),
            MnoteCalloutKind.Important => ("#341818", "#EF4444", "IMPORTANT"),
            _ => ("#182635", "#3B82F6", "INFO")
        };
        bool isLight = ActualTheme == ElementTheme.Light;
        if (isLight)
        {
            bgHex = block.CalloutKind switch
            {
                MnoteCalloutKind.Tip => "#ECFDF5",
                MnoteCalloutKind.Warning => "#FFFBEB",
                MnoteCalloutKind.Important => "#FEF2F2",
                _ => "#EFF6FF"
            };
        }

        var border = new Border
        {
            Background = ColorPaletteHelper.ToBrushOrTransparent(bgHex),
            BorderBrush = ColorPaletteHelper.ToBrushOrTransparent(barHex),
            BorderThickness = new Thickness(4, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 4, 0, 4)
        };
        var stack = new StackPanel { Spacing = 2 };
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        headerRow.Children.Add(new TextBlock
        {
            Text = label, FontSize = 11, FontWeight = FontWeights.Bold,
            Foreground = ColorPaletteHelper.ToBrushOrTransparent(barHex), VerticalAlignment = VerticalAlignment.Center
        });
        foreach (MnoteCalloutKind k in Enum.GetValues<MnoteCalloutKind>())
        {
            if (k == block.CalloutKind) continue;
            var captured = k;
            headerRow.Children.Add(MakeMiniButton(k.ToString(), () => { PushUndoSnapshot(); block.CalloutKind = captured; RenderAllBlocks(); NotifyChanged(); }));
        }
        stack.Children.Add(headerRow);
        stack.Children.Add(BuildRichTextControl(block));
        border.Child = stack;
        return border;
    }

    private FrameworkElement BuildQuoteControl(MnoteBlock block)
    {
        var border = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 255, 106, 0)),
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(14, 4, 8, 4),
            Margin = new Thickness(12, 4, 0, 4),
            Child = BuildRichTextControl(block)
        };
        return border;
    }

    private FrameworkElement BuildCodeBlockControl(MnoteBlock block)
    {
        block.FontFamily ??= "Cascadia Mono";
        bool isDark = ActualTheme == ElementTheme.Dark;
        var border = new Border
        {
            Background = new SolidColorBrush(isDark ? Color.FromArgb(255, 24, 24, 24) : Color.FromArgb(255, 245, 245, 245)),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 4, 0, 4),
            Child = BuildRichTextControl(block)
        };
        return border;
    }

    private FrameworkElement BuildDividerControl(MnoteBlock block)
    {
        block.Divider ??= new MnoteDividerData();
        var d = block.Divider;
        var selBorder = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 10, 4, 10), Background = new SolidColorBrush(Colors.Transparent) };
        var stack = new StackPanel { Spacing = 6 };

        var lineBrush = !string.IsNullOrEmpty(d.ColorHex)
            ? ColorPaletteHelper.ToBrushOrTransparent(d.ColorHex)
            : (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

        if (d.Style == MnoteDividerStyle.Double)
        {
            var dbl = new StackPanel { Spacing = 3 };
            dbl.Children.Add(new Rectangle { Height = Math.Max(1, d.Thickness), Fill = lineBrush });
            dbl.Children.Add(new Rectangle { Height = Math.Max(1, d.Thickness), Fill = lineBrush });
            stack.Children.Add(dbl);
        }
        else
        {
            var line = new Rectangle { Height = Math.Max(1, d.Thickness), Fill = lineBrush };
            if (d.Style is MnoteDividerStyle.Dashed or MnoteDividerStyle.Dotted)
            {
                var l = new Line
                {
                    X1 = 0, X2 = 2000, Y1 = 1, Y2 = 1,
                    Stroke = lineBrush, StrokeThickness = Math.Max(1.5, d.Thickness),
                    StrokeDashArray = d.Style == MnoteDividerStyle.Dashed ? [6, 4] : [1.5, 3],
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                var clip = new Border { Child = l, HorizontalAlignment = HorizontalAlignment.Stretch, Height = Math.Max(4, d.Thickness + 2) };
                stack.Children.Add(clip);
            }
            else
            {
                stack.Children.Add(line);
            }
        }

        // Compact style picker when selected
        var opts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Visibility = _activeBlockId == block.Id ? Visibility.Visible : Visibility.Collapsed };
        foreach (MnoteDividerStyle st in Enum.GetValues<MnoteDividerStyle>())
        {
            var cap = st;
            opts.Children.Add(MakeMiniButton(st.ToString(), () => { PushUndoSnapshot(); d.Style = cap; if (cap == MnoteDividerStyle.Accent) d.ColorHex = "#FF6A00"; RenderAllBlocks(); NotifyChanged(); }));
        }
        var colorBtn = MakeMiniButton("Color", () => { });
        colorBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); d.ColorHex = hex; RenderAllBlocks(); NotifyChanged(); }, "Line color");
        opts.Children.Add(colorBtn);
        opts.Children.Add(MakeMiniButton("Remove", () => DeleteBlock(block.Id)));
        stack.Children.Add(opts);

        selBorder.Child = stack;
        selBorder.Tapped += (_, _) => { SelectNonTextBlock(block); opts.Visibility = Visibility.Visible; };
        _blockSelectionBorders[block.Id] = selBorder;
        return selBorder;
    }

    private FrameworkElement BuildPageBreakControl(MnoteBlock block)
    {
        var selBorder = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 10, 4, 10), Background = new SolidColorBrush(Colors.Transparent) };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brush = new SolidColorBrush(Color.FromArgb(140, 255, 106, 0));
        var l1 = new Border { BorderBrush = brush, BorderThickness = new Thickness(0, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = "PAGE BREAK", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = brush, CharacterSpacing = 120 };
        var l2 = new Border { BorderBrush = brush, BorderThickness = new Thickness(0, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(l1, 0); Grid.SetColumn(label, 1); Grid.SetColumn(l2, 2);
        grid.Children.Add(l1); grid.Children.Add(label); grid.Children.Add(l2);

        selBorder.Child = grid;
        selBorder.Tapped += (_, _) => SelectNonTextBlock(block);
        _blockSelectionBorders[block.Id] = selBorder;
        return selBorder;
    }

    private FrameworkElement BuildSpacerControl(MnoteBlock block)
    {
        var selBorder = new Border
        {
            Height = Math.Clamp(block.SpacerHeight, 8, 160),
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(4)
        };
        selBorder.Tapped += (_, _) => SelectNonTextBlock(block);
        _blockSelectionBorders[block.Id] = selBorder;
        return selBorder;
    }

    private FrameworkElement BuildChecklistControl(MnoteBlock block)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(2, 4, 2, 4) };
        for (int i = 0; i < block.ChecklistItems.Count; i++)
        {
            var item = block.ChecklistItems[i];
            int itemIdx = i;
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new CheckBox { IsChecked = item.IsChecked, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center };
            var textBox = new TextBox
            {
                Text = item.Text, PlaceholderText = "Checklist item",
                BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
                FontSize = 14 * (_zoomPercent / 100.0), Opacity = item.IsChecked ? 0.6 : 1.0,
                VerticalAlignment = VerticalAlignment.Center
            };
            LockSteadyBackgroundResources(textBox);

            var removeBtn = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(4), MinWidth = 24, MinHeight = 24, Opacity = 0.5,
                Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }
            };

            check.Click += (_, _) => { PushUndoSnapshot(); item.IsChecked = check.IsChecked == true; textBox.Opacity = item.IsChecked ? 0.6 : 1.0; NotifyChanged(); };
            textBox.GotFocus += (_, _) => _activeBlockId = block.Id;
            textBox.TextChanged += (_, _) => { if (_isRendering) return; item.Text = textBox.Text; NotifyChanged(); };
            textBox.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter)
                {
                    PushUndoSnapshot();
                    block.ChecklistItems.Insert(itemIdx + 1, new MnoteChecklistItem());
                    RenderAllBlocks();
                    NotifyChanged();
                    e.Handled = true;
                }
            };
            removeBtn.Click += (_, _) =>
            {
                PushUndoSnapshot();
                block.ChecklistItems.Remove(item);
                if (block.ChecklistItems.Count == 0) _document.Blocks.Remove(block);
                EnsureTrailingParagraph();
                RenderAllBlocks();
                NotifyChanged();
            };

            Grid.SetColumn(check, 0); Grid.SetColumn(textBox, 1); Grid.SetColumn(removeBtn, 2);
            row.Children.Add(check); row.Children.Add(textBox); row.Children.Add(removeBtn);
            panel.Children.Add(row);
        }

        var addBtn = new HyperlinkButton { Content = "+ Add item", FontSize = 12, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(26, 0, 0, 0) };
        addBtn.Click += (_, _) => { PushUndoSnapshot(); block.ChecklistItems.Add(new MnoteChecklistItem()); RenderAllBlocks(); NotifyChanged(); };
        panel.Children.Add(addBtn);
        return panel;
    }

    // --- Rich Table Control (Header BG, Cell BG, Striped Rows, Border Color/Thickness, Text Color, Alignment, Format Painter) ---

    private FrameworkElement BuildTableControl(MnoteBlock block)
    {
        block.Table ??= MnoteTableData.CreateDefault(3, 3);
        block.Table.EnsureRectangular();
        var table = block.Table;
        var st = table.Style ?? new MnoteTableStyle();

        var outerBorder = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Background = new SolidColorBrush(Colors.Transparent) };
        var wrapper = new StackPanel { Spacing = 6, Margin = new Thickness(2, 4, 2, 4) };

        // Rich Table Toolbar
        var barScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        bar.Children.Add(MakeMiniButton("+ Row", () => { PushUndoSnapshot(); table.AddRow(); RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("− Row", () => { PushUndoSnapshot(); table.RemoveLastRow(); RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("+ Col", () => { PushUndoSnapshot(); table.AddColumn(); RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("− Col", () => { PushUndoSnapshot(); table.RemoveLastColumn(); RenderAllBlocks(); NotifyChanged(); }));

        var hdrBgBtn = MakeMiniButton("Header BG", () => { });
        hdrBgBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); st.HeaderBgHex = hex; RenderAllBlocks(); NotifyChanged(); }, "Header background");
        bar.Children.Add(hdrBgBtn);

        var cellBgBtn = MakeMiniButton("Cell BG", () => { });
        cellBgBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); st.CellBgHex = hex; RenderAllBlocks(); NotifyChanged(); }, "Cell background");
        bar.Children.Add(cellBgBtn);

        var textClrBtn = MakeMiniButton("Text Color", () => { });
        textClrBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); st.TextColorHex = hex; RenderAllBlocks(); NotifyChanged(); }, "Table text color");
        bar.Children.Add(textClrBtn);

        var bdrClrBtn = MakeMiniButton("Border", () => { });
        bdrClrBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); st.BorderColorHex = hex; st.ShowBorders = true; RenderAllBlocks(); NotifyChanged(); }, "Border color");
        bar.Children.Add(bdrClrBtn);

        bar.Children.Add(MakeMiniButton(st.StripedRows ? "Striped ✓" : "Striped", () => { PushUndoSnapshot(); st.StripedRows = !st.StripedRows; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton(st.ShowBorders ? "Borders ✓" : "No Borders", () => { PushUndoSnapshot(); st.ShowBorders = !st.ShowBorders; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("L", () => { PushUndoSnapshot(); st.CellAlignment = "Left"; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("C", () => { PushUndoSnapshot(); st.CellAlignment = "Center"; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("R", () => { PushUndoSnapshot(); st.CellAlignment = "Right"; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("Remove", () => DeleteBlock(block.Id)));
        barScroll.Content = bar;
        wrapper.Children.Add(barScroll);

        var borderBrush = !string.IsNullOrEmpty(st.BorderColorHex)
            ? ColorPaletteHelper.ToBrushOrTransparent(st.BorderColorHex)
            : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        double bThick = st.ShowBorders ? Math.Max(1, st.BorderThickness) : 0;

        var gridBorder = new Border
        {
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(bThick),
            CornerRadius = new CornerRadius(4)
        };
        var scroller = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var grid = new Grid();

        int cols = Math.Max(1, table.ColumnCount);
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 110 });
        for (int r = 0; r < table.RowCount; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var align = st.CellAlignment switch { "Center" => TextAlignment.Center, "Right" => TextAlignment.Right, _ => TextAlignment.Left };

        for (int r = 0; r < table.RowCount; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int rowIdx = r, colIdx = c;
                bool isHeader = r == 0 && table.HasHeaderRow;

                Brush cellBg = new SolidColorBrush(Colors.Transparent);
                if (isHeader)
                    cellBg = !string.IsNullOrEmpty(st.HeaderBgHex) ? ColorPaletteHelper.ToBrushOrTransparent(st.HeaderBgHex) : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
                else if (st.StripedRows && r % 2 == 0)
                    cellBg = !string.IsNullOrEmpty(st.AltRowBgHex) ? ColorPaletteHelper.ToBrushOrTransparent(st.AltRowBgHex) : (Brush)Application.Current.Resources["SubtleFillColorTertiaryBrush"];
                else if (!string.IsNullOrEmpty(st.CellBgHex))
                    cellBg = ColorPaletteHelper.ToBrushOrTransparent(st.CellBgHex);

                var cellBorder = new Border
                {
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(c > 0 ? bThick : 0, r > 0 ? bThick : 0, 0, 0),
                    Background = cellBg
                };

                var cellBox = new TextBox
                {
                    Text = table.Rows[r][c],
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                    FontSize = 13 * (_zoomPercent / 100.0),
                    Padding = new Thickness(st.CellPadding, Math.Max(4, st.CellPadding - 2), st.CellPadding, Math.Max(4, st.CellPadding - 2)),
                    TextWrapping = TextWrapping.Wrap,
                    AcceptsReturn = true,
                    TextAlignment = align
                };
                if (!string.IsNullOrEmpty(isHeader ? (st.HeaderTextHex ?? st.TextColorHex) : st.TextColorHex))
                    cellBox.Foreground = ColorPaletteHelper.ToBrushOrTransparent(isHeader ? (st.HeaderTextHex ?? st.TextColorHex) : st.TextColorHex);

                LockSteadyBackgroundResources(cellBox);
                cellBox.GotFocus += (_, _) =>
                {
                    _activeBlockId = block.Id;
                    if (_painterTableStyle is not null) ApplyPainterIfActive(block);
                };
                cellBox.TextChanged += (_, _) => { if (_isRendering) return; table.Rows[rowIdx][colIdx] = cellBox.Text; NotifyChanged(); };

                cellBorder.Child = cellBox;
                Grid.SetRow(cellBorder, r); Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }

        scroller.Content = grid;
        gridBorder.Child = scroller;
        wrapper.Children.Add(gridBorder);
        outerBorder.Child = wrapper;
        outerBorder.Tapped += (_, _) =>
        {
            _activeBlockId = block.Id;
            if (_painterTableStyle is not null) ApplyPainterIfActive(block);
        };
        _blockSelectionBorders[block.Id] = outerBorder;
        return outerBorder;
    }

    // --- Interactive Image Control (Drag Move, Corner Resize Handle, Select/Delete, Caption) ---

    private FrameworkElement BuildImageControl(MnoteBlock block)
    {
        var align = ParseAlign(block.ImageAlignment);
        var panel = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(2, 6, 2, 6),
            HorizontalAlignment = align,
            RenderTransform = new TranslateTransform { X = block.ImageOffsetX, Y = block.ImageOffsetY }
        };

        var image = new Image
        {
            Width = Math.Clamp(block.ImageWidth, 80, 960),
            MaxHeight = 620,
            HorizontalAlignment = HorizontalAlignment.Center,
            Stretch = Stretch.Uniform
        };
        if (!string.IsNullOrEmpty(block.ImageAssetId) && _document.AssetBytes.TryGetValue(block.ImageAssetId, out var bytes))
            _ = LoadBitmapIntoImageAsync(image, bytes);

        var imageContainer = new Grid { HorizontalAlignment = align };
        var imageBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(3),
            Background = new SolidColorBrush(Colors.Transparent),
            Child = image
        };

        // Visual corner drag-to-resize grip (bottom-right)
        var resizeGrip = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(230, 255, 106, 0)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -4, -4),
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY
        };
        ToolTipService.SetToolTip(resizeGrip, "Drag to resize image");

        // Move drag handle (top-left)
        var moveGrip = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(200, 30, 30, 30)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4),
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY,
            Child = new FontIcon { Glyph = "\uE7C2", FontSize = 11, Foreground = new SolidColorBrush(Colors.White) }
        };
        ToolTipService.SetToolTip(moveGrip, "Drag to reposition image");

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = align };
        var slider = new Slider { Minimum = 80, Maximum = 920, Value = Math.Clamp(block.ImageWidth, 80, 920), Width = 120, StepFrequency = 10, VerticalAlignment = VerticalAlignment.Center };
        var sizeLabel = new TextBlock { Text = $"{Math.Round(slider.Value)} px", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };

        slider.ValueChanged += (_, e) => { block.ImageWidth = e.NewValue; image.Width = e.NewValue; sizeLabel.Text = $"{Math.Round(e.NewValue)} px"; NotifyChanged(); };
        resizeGrip.ManipulationDelta += (_, e) =>
        {
            double nextW = Math.Clamp(block.ImageWidth + e.Delta.Translation.X, 80, 960);
            block.ImageWidth = nextW;
            image.Width = nextW;
            slider.Value = nextW;
            sizeLabel.Text = $"{Math.Round(nextW)} px";
            NotifyChanged();
        };
        moveGrip.ManipulationDelta += (_, e) =>
        {
            if (panel.RenderTransform is TranslateTransform t)
            {
                t.X += e.Delta.Translation.X;
                t.Y += e.Delta.Translation.Y;
                block.ImageOffsetX = t.X;
                block.ImageOffsetY = t.Y;
                NotifyChanged();
            }
        };

        controls.Children.Add(slider);
        controls.Children.Add(sizeLabel);
        controls.Children.Add(MakeMiniButton("S", () => slider.Value = 260));
        controls.Children.Add(MakeMiniButton("M", () => slider.Value = 480));
        controls.Children.Add(MakeMiniButton("L", () => slider.Value = 720));
        controls.Children.Add(MakeMiniButton("Left", () => SetImageAlign(block, "Left", panel, imageContainer, controls)));
        controls.Children.Add(MakeMiniButton("Center", () => SetImageAlign(block, "Center", panel, imageContainer, controls)));
        controls.Children.Add(MakeMiniButton("Right", () => SetImageAlign(block, "Right", panel, imageContainer, controls)));
        controls.Children.Add(MakeMiniButton("Reset Pos", () =>
        {
            block.ImageOffsetX = 0; block.ImageOffsetY = 0;
            if (panel.RenderTransform is TranslateTransform t) { t.X = 0; t.Y = 0; }
            NotifyChanged();
        }));
        controls.Children.Add(MakeMiniButton("Remove", () => DeleteBlock(block.Id)));

        imageContainer.Children.Add(imageBorder);
        imageContainer.Children.Add(moveGrip);
        imageContainer.Children.Add(resizeGrip);
        imageContainer.Tapped += (_, _) => SelectNonTextBlock(block);

        var caption = new TextBox
        {
            Text = block.ImageCaption, PlaceholderText = "Add caption (optional)",
            BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
            FontSize = 12, Width = Math.Clamp(block.ImageWidth, 180, 640),
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center
        };
        LockSteadyBackgroundResources(caption);
        caption.TextChanged += (_, _) => { if (_isRendering) return; block.ImageCaption = caption.Text; NotifyChanged(); };

        panel.Children.Add(controls);
        panel.Children.Add(imageContainer);
        panel.Children.Add(caption);
        _blockSelectionBorders[block.Id] = imageBorder;
        return panel;
    }

    private void SetImageAlign(MnoteBlock block, string alignName, FrameworkElement panel, FrameworkElement imgContainer, FrameworkElement controls)
    {
        block.ImageAlignment = alignName;
        var a = ParseAlign(alignName);
        panel.HorizontalAlignment = a;
        imgContainer.HorizontalAlignment = a;
        controls.HorizontalAlignment = a;
        NotifyChanged();
    }

    // --- Customizable Vector Shape Control (Fill, Stroke, Width, Opacity, Shadow, Rotation, Corner Radius, Drag Move/Resize, Label) ---

    private FrameworkElement BuildShapeControl(MnoteBlock block)
    {
        block.Shape ??= new MnoteShapeData();
        var sh = block.Shape;
        var align = ParseAlign(sh.Alignment);

        var wrapper = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(4, 8, 4, 8),
            HorizontalAlignment = align,
            RenderTransform = new TranslateTransform { X = sh.OffsetX, Y = sh.OffsetY }
        };

        // Compact customization toolbar
        var barScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };

        var kindCombo = new ComboBox { Width = 132, Height = 26, FontSize = 11.5 };
        foreach (MnoteShapeKind k in Enum.GetValues<MnoteShapeKind>())
            kindCombo.Items.Add(k.ToString());
        kindCombo.SelectedItem = sh.Kind.ToString();
        kindCombo.SelectionChanged += (_, _) =>
        {
            if (_isRendering || kindCombo.SelectedItem is not string name) return;
            if (Enum.TryParse<MnoteShapeKind>(name, out var parsed)) { PushUndoSnapshot(); sh.Kind = parsed; RenderAllBlocks(); NotifyChanged(); }
        };
        bar.Children.Add(kindCombo);

        var fillBtn = MakeMiniButton("Fill", () => { });
        fillBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); sh.FillColorHex = hex ?? "transparent"; RenderAllBlocks(); NotifyChanged(); }, "Shape fill");
        bar.Children.Add(fillBtn);

        var strokeBtn = MakeMiniButton("Stroke", () => { });
        strokeBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); sh.StrokeColorHex = hex ?? "transparent"; RenderAllBlocks(); NotifyChanged(); }, "Stroke color");
        bar.Children.Add(strokeBtn);

        var txtBtn = MakeMiniButton("Text Clr", () => { });
        txtBtn.Flyout = ColorPaletteHelper.BuildColorPickerFlyout(hex => { PushUndoSnapshot(); sh.TextColorHex = hex ?? "#FFFFFF"; RenderAllBlocks(); NotifyChanged(); }, "Label color");
        bar.Children.Add(txtBtn);

        bar.Children.Add(MakeMiniButton(sh.DropShadow ? "Shadow ✓" : "Shadow", () => { PushUndoSnapshot(); sh.DropShadow = !sh.DropShadow; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton($"W:{sh.StrokeWidth:0}", () => { PushUndoSnapshot(); sh.StrokeWidth = (sh.StrokeWidth + 2) % 10; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton($"{Math.Round(sh.Opacity * 100)}%", () => { PushUndoSnapshot(); sh.Opacity = sh.Opacity <= 0.35 ? 1.0 : Math.Round(sh.Opacity - 0.25, 2); RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton($"↻{sh.RotationDegrees:0}°", () => { PushUndoSnapshot(); sh.RotationDegrees = (sh.RotationDegrees + 15) % 360; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("L", () => { sh.Alignment = "Left"; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("C", () => { sh.Alignment = "Center"; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("R", () => { sh.Alignment = "Right"; RenderAllBlocks(); NotifyChanged(); }));
        bar.Children.Add(MakeMiniButton("Remove", () => DeleteBlock(block.Id)));
        barScroll.Content = bar;

        // Render vector shape
        var hostGrid = new Grid
        {
            Width = Math.Clamp(sh.Width, 60, 880),
            Height = Math.Clamp(sh.Height, 24, 480),
            HorizontalAlignment = align,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = sh.RotationDegrees }
        };

        // Optional drop shadow layer
        Brush fillBrush = sh.FillColorHex == "transparent" ? new SolidColorBrush(Colors.Transparent) : ColorPaletteHelper.ToBrushOrTransparent(sh.FillColorHex);
        Brush strokeBrush = sh.StrokeColorHex == "transparent" ? new SolidColorBrush(Colors.Transparent) : ColorPaletteHelper.ToBrushOrTransparent(sh.StrokeColorHex);

        if (sh.DropShadow && sh.Kind != MnoteShapeKind.Line)
        {
            var shadowEl = CreateVectorShapeElement(sh, new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), new SolidColorBrush(Colors.Transparent));
            shadowEl.RenderTransform = new TranslateTransform { X = sh.ShadowDepth, Y = sh.ShadowDepth };
            hostGrid.Children.Add(shadowEl);
        }

        var mainShape = CreateVectorShapeElement(sh, fillBrush, strokeBrush);
        mainShape.Opacity = Math.Clamp(sh.Opacity, 0.1, 1.0);
        hostGrid.Children.Add(mainShape);

        // Centered editable label
        if (sh.Kind != MnoteShapeKind.Line)
        {
            var labelBox = new TextBox
            {
                Text = sh.Label, PlaceholderText = "Label",
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = ColorPaletteHelper.ToBrushOrTransparent(sh.TextColorHex),
                FontSize = 14, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(40, sh.Width - 28)
            };
            LockSteadyBackgroundResources(labelBox);
            labelBox.GotFocus += (_, _) => _activeBlockId = block.Id;
            labelBox.TextChanged += (_, _) => { if (_isRendering) return; sh.Label = labelBox.Text; NotifyChanged(); };
            hostGrid.Children.Add(labelBox);
        }

        // Move & resize grips
        var outer = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6), Background = new SolidColorBrush(Colors.Transparent) };
        var moveGrip = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(190, 20, 20, 20)),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY,
            Child = new FontIcon { Glyph = "\uE7C2", FontSize = 10, Foreground = new SolidColorBrush(Colors.White) }
        };
        moveGrip.ManipulationDelta += (_, e) =>
        {
            if (wrapper.RenderTransform is TranslateTransform t)
            {
                t.X += e.Delta.Translation.X; t.Y += e.Delta.Translation.Y;
                sh.OffsetX = t.X; sh.OffsetY = t.Y; NotifyChanged();
            }
        };

        var resizeGrip = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(230, 255, 106, 0)),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY
        };
        resizeGrip.ManipulationDelta += (_, e) =>
        {
            sh.Width = Math.Clamp(sh.Width + e.Delta.Translation.X, 60, 880);
            sh.Height = Math.Clamp(sh.Height + e.Delta.Translation.Y, 24, 480);
            hostGrid.Width = sh.Width;
            hostGrid.Height = sh.Height;
            NotifyChanged();
        };

        var interactiveGrid = new Grid { HorizontalAlignment = align };
        interactiveGrid.Children.Add(hostGrid);
        interactiveGrid.Children.Add(moveGrip);
        interactiveGrid.Children.Add(resizeGrip);
        interactiveGrid.Tapped += (_, _) => SelectNonTextBlock(block);

        wrapper.Children.Add(barScroll);
        wrapper.Children.Add(interactiveGrid);
        outer.Child = wrapper;
        _blockSelectionBorders[block.Id] = outer;
        return outer;
    }

    private static FrameworkElement CreateVectorShapeElement(MnoteShapeData sh, Brush fill, Brush stroke)
    {
        double w = Math.Clamp(sh.Width, 60, 880);
        double h = Math.Clamp(sh.Height, 24, 480);
        return sh.Kind switch
        {
            MnoteShapeKind.Rectangle => new Rectangle { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth },
            MnoteShapeKind.RoundedRectangle => new Rectangle { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth, RadiusX = sh.CornerRadius, RadiusY = sh.CornerRadius },
            MnoteShapeKind.Ellipse => new Ellipse { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth },
            MnoteShapeKind.Triangle => new Polygon { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth, Points = [new Point(w / 2, 2), new Point(w - 2, h - 2), new Point(2, h - 2)], Stretch = Stretch.Fill },
            MnoteShapeKind.Diamond => new Polygon { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth, Points = [new Point(w / 2, 2), new Point(w - 2, h / 2), new Point(w / 2, h - 2), new Point(2, h / 2)], Stretch = Stretch.Fill },
            MnoteShapeKind.ArrowRight => new Polygon { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth, Points = [new Point(0, h * 0.25), new Point(w * 0.65, h * 0.25), new Point(w * 0.65, 0), new Point(w, h / 2), new Point(w * 0.65, h), new Point(w * 0.65, h * 0.75), new Point(0, h * 0.75)], Stretch = Stretch.Fill },
            MnoteShapeKind.Star => BuildStarPolygon(w, h, fill, stroke, sh.StrokeWidth),
            MnoteShapeKind.Line => new Line { X1 = 0, Y1 = h / 2, X2 = w, Y2 = h / 2, Stroke = stroke, StrokeThickness = Math.Max(2, sh.StrokeWidth), Stretch = Stretch.None },
            _ => new Rectangle { Fill = fill, Stroke = stroke, StrokeThickness = sh.StrokeWidth }
        };
    }

    private static Polygon BuildStarPolygon(double w, double h, Brush fill, Brush stroke, double strokeW)
    {
        var pts = new PointCollection();
        double cx = w / 2, cy = h / 2;
        double rxOuter = w * 0.48, ryOuter = h * 0.48;
        double rxInner = rxOuter * 0.42, ryInner = ryOuter * 0.42;
        for (int i = 0; i < 10; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI / 5;
            double rx = i % 2 == 0 ? rxOuter : rxInner;
            double ry = i % 2 == 0 ? ryOuter : ryInner;
            pts.Add(new Point(cx + Math.Cos(angle) * rx, cy + Math.Sin(angle) * ry));
        }
        return new Polygon { Fill = fill, Stroke = stroke, StrokeThickness = strokeW, Points = pts, Stretch = Stretch.Fill };
    }

    // --- Helpers ---

    private static HorizontalAlignment ParseAlign(string? name) => (name ?? "Center").ToLowerInvariant() switch
    {
        "left" => HorizontalAlignment.Left,
        "right" => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center
    };

    private static async Task LoadBitmapIntoImageAsync(Image image, byte[] bytes)
    {
        try
        {
            using var ms = new InMemoryRandomAccessStream();
            await ms.WriteAsync(bytes.AsBuffer());
            ms.Seek(0);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(ms);
            image.Source = bmp;
        }
        catch { }
    }

    private static Button MakeMiniButton(string text, Action onClick)
    {
        var btn = new Button { Content = text, FontSize = 11, Padding = new Thickness(7, 2, 7, 2), MinHeight = 24, CornerRadius = new CornerRadius(4) };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void MoveBlock(string blockId, int delta)
    {
        int idx = _document.Blocks.FindIndex(b => b.Id == blockId);
        int target = idx + delta;
        if (idx < 0 || target < 0 || target >= _document.Blocks.Count) return;
        PushUndoSnapshot();
        var item = _document.Blocks[idx];
        _document.Blocks.RemoveAt(idx);
        _document.Blocks.Insert(target, item);
        RenderAllBlocks();
        NotifyChanged();
    }

    private void DeleteBlock(string blockId)
    {
        PushUndoSnapshot();
        _document.Blocks.RemoveAll(b => b.Id == blockId);
        MnoteSerializer.PruneUnusedAssets(_document);
        EnsureTrailingParagraph();
        _activeBlockId = _document.Blocks.LastOrDefault()?.Id;
        RenderAllBlocks();
        FocusPrimaryEditor();
        NotifyChanged();
    }

    private int GetNumberedListIndex(int blockIndex)
    {
        int count = 1;
        for (int i = blockIndex - 1; i >= 0; i--)
        {
            if (_document.Blocks[i].Type == MnoteBlockType.NumberedList) count++;
            else break;
        }
        return count;
    }

    private static double GetBaseFontSize(MnoteBlock block) => block.FontSize ?? block.Type switch
    {
        MnoteBlockType.Title => 30,
        MnoteBlockType.Subtitle => 17,
        MnoteBlockType.Heading1 => 24,
        MnoteBlockType.Heading2 => 19,
        MnoteBlockType.Heading3 => 16,
        MnoteBlockType.CodeBlock => 13,
        _ => 14
    };

    private static bool IsKeyDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static void LockSteadyBackgroundResources(Control control)
    {
        var transparent = new SolidColorBrush(Colors.Transparent);
        control.Resources["TextControlBackground"] = transparent;
        control.Resources["TextControlBackgroundPointerOver"] = transparent;
        control.Resources["TextControlBackgroundFocused"] = transparent;
        control.Resources["TextControlBackgroundDisabled"] = transparent;
        control.Resources["TextControlBorderBrush"] = transparent;
        control.Resources["TextControlBorderBrushPointerOver"] = transparent;
        control.Resources["TextControlBorderBrushFocused"] = transparent;
        control.Resources["TextControlBorderBrushDisabled"] = transparent;
        control.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
    }

    private static string NormalizeForDirtyCheck(string text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');

    private void NotifyChanged() => DocumentChanged?.Invoke(this, EventArgs.Empty);
}
