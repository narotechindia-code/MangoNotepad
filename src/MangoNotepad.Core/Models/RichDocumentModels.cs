using System.Text.Json.Serialization;

namespace MangoNotepad.Core.Models;

/// <summary>
/// Versioned .mnote document format (schema v2 — backward compatible with v1).
/// Persisted as a ZIP package containing manifest.json, document.json, and assets/&lt;assetId&gt;.&lt;ext&gt;.
/// </summary>
public sealed class MnoteDocument
{
    public const int CurrentSchemaVersion = 2;
    public const string FileExtension = ".mnote";

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("documentId")]
    public string DocumentId { get; set; } = Guid.NewGuid().ToString("N");

    [JsonPropertyName("title")]
    public string Title { get; set; } = "Untitled";

    [JsonPropertyName("gridStyle")]
    public GridOverlayStyle GridStyle { get; set; } = GridOverlayStyle.None;

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("modifiedAt")]
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("blocks")]
    public List<MnoteBlock> Blocks { get; set; } = [new MnoteBlock { Type = MnoteBlockType.Paragraph }];

    [JsonPropertyName("assets")]
    public List<MnoteAssetManifestItem> Assets { get; set; } = [];

    [JsonIgnore]
    public Dictionary<string, byte[]> AssetBytes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public MnoteDocument CloneMetadataAndStructure() => new()
    {
        SchemaVersion = SchemaVersion,
        DocumentId = DocumentId,
        Title = Title,
        GridStyle = GridStyle,
        CreatedAt = CreatedAt,
        ModifiedAt = ModifiedAt,
        Blocks = Blocks.Select(b => b.DeepClone()).ToList(),
        Assets = Assets.Select(a => new MnoteAssetManifestItem
        {
            AssetId = a.AssetId,
            FileName = a.FileName,
            MimeType = a.MimeType,
            Sha256 = a.Sha256,
            SizeBytes = a.SizeBytes
        }).ToList(),
        AssetBytes = new Dictionary<string, byte[]>(AssetBytes, StringComparer.OrdinalIgnoreCase)
    };

    public string ExtractSearchablePlainText()
    {
        var parts = new List<string>();
        foreach (var block in Blocks)
        {
            switch (block.Type)
            {
                case MnoteBlockType.Paragraph:
                case MnoteBlockType.Heading1:
                case MnoteBlockType.Heading2:
                case MnoteBlockType.Heading3:
                case MnoteBlockType.Title:
                case MnoteBlockType.Subtitle:
                case MnoteBlockType.BulletList:
                case MnoteBlockType.NumberedList:
                case MnoteBlockType.Quote:
                case MnoteBlockType.Callout:
                case MnoteBlockType.CodeBlock:
                    parts.Add(block.PlainText ?? string.Empty);
                    break;
                case MnoteBlockType.Checklist:
                    foreach (var item in block.ChecklistItems)
                        parts.Add($"{(item.IsChecked ? "[x]" : "[ ]")} {item.Text}");
                    break;
                case MnoteBlockType.Table when block.Table is not null:
                    foreach (var row in block.Table.Rows)
                        parts.Add(string.Join(" | ", row));
                    break;
                case MnoteBlockType.Image:
                    if (!string.IsNullOrWhiteSpace(block.ImageCaption))
                        parts.Add(block.ImageCaption);
                    break;
                case MnoteBlockType.Shape when block.Shape is not null:
                    if (!string.IsNullOrWhiteSpace(block.Shape.Label))
                        parts.Add(block.Shape.Label);
                    break;
                case MnoteBlockType.Divider:
                    parts.Add("---");
                    break;
                case MnoteBlockType.PageBreak:
                    parts.Add("[Page Break]");
                    break;
            }
        }
        return string.Join(Environment.NewLine, parts);
    }

    public bool HasRichContent()
    {
        foreach (var block in Blocks)
        {
            if (block.Type != MnoteBlockType.Paragraph)
                return true;
            if (!string.IsNullOrEmpty(block.TextAlign) && !string.Equals(block.TextAlign, "Left", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(block.TextColorHex) || !string.IsNullOrEmpty(block.HighlightHex))
                return true;
            if (!string.IsNullOrEmpty(block.RtfContent))
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(
                        block.RtfContent,
                        @"\\(b|i|ul|strike)(?![0a-zA-Z])|\\ul(?!none)[a-z]+"))
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static MnoteDocument FromPlainText(string text, string documentId, string title) => new()
    {
        DocumentId = documentId,
        Title = title,
        Blocks =
        [
            new MnoteBlock
            {
                Type = MnoteBlockType.Paragraph,
                PlainText = text.Replace("\r\n", "\n").Replace('\r', '\n')
            }
        ]
    };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GridOverlayStyle
{
    None,
    Square,
    Ruled,
    Dots
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MnoteBlockType
{
    Paragraph,
    Title,
    Subtitle,
    Heading1,
    Heading2,
    Heading3,
    BulletList,
    NumberedList,
    Checklist,
    Table,
    Image,
    Shape,
    Divider,
    PageBreak,
    Callout,
    Quote,
    CodeBlock,
    Spacer
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MnoteShapeKind
{
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Triangle,
    Diamond,
    ArrowRight,
    Star,
    Line
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MnoteDividerStyle
{
    Solid,
    Dashed,
    Dotted,
    Double,
    Accent
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MnoteCalloutKind
{
    Info,
    Tip,
    Warning,
    Important
}

public sealed class MnoteBlock
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [JsonPropertyName("type")]
    public MnoteBlockType Type { get; set; } = MnoteBlockType.Paragraph;

    [JsonPropertyName("rtf")]
    public string RtfContent { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string PlainText { get; set; } = string.Empty;

    [JsonPropertyName("fontFamily")]
    public string? FontFamily { get; set; }

    [JsonPropertyName("fontSize")]
    public double? FontSize { get; set; }

    [JsonPropertyName("textAlign")]
    public string? TextAlign { get; set; } = "Left";

    [JsonPropertyName("textColor")]
    public string? TextColorHex { get; set; }

    [JsonPropertyName("highlight")]
    public string? HighlightHex { get; set; }

    [JsonPropertyName("calloutKind")]
    public MnoteCalloutKind CalloutKind { get; set; } = MnoteCalloutKind.Info;

    [JsonPropertyName("checklistItems")]
    public List<MnoteChecklistItem> ChecklistItems { get; set; } = [];

    [JsonPropertyName("table")]
    public MnoteTableData? Table { get; set; }

    [JsonPropertyName("imageAssetId")]
    public string? ImageAssetId { get; set; }

    [JsonPropertyName("imageWidth")]
    public double ImageWidth { get; set; } = 480;

    [JsonPropertyName("imageAlign")]
    public string ImageAlignment { get; set; } = "Center";

    [JsonPropertyName("imageOffsetX")]
    public double ImageOffsetX { get; set; }

    [JsonPropertyName("imageOffsetY")]
    public double ImageOffsetY { get; set; }

    [JsonPropertyName("imageCaption")]
    public string ImageCaption { get; set; } = string.Empty;

    [JsonPropertyName("shape")]
    public MnoteShapeData? Shape { get; set; }

    [JsonPropertyName("divider")]
    public MnoteDividerData? Divider { get; set; }

    [JsonPropertyName("spacerHeight")]
    public double SpacerHeight { get; set; } = 24;

    public MnoteBlock DeepClone() => new()
    {
        Id = Id,
        Type = Type,
        RtfContent = RtfContent,
        PlainText = PlainText,
        FontFamily = FontFamily,
        FontSize = FontSize,
        TextAlign = TextAlign,
        TextColorHex = TextColorHex,
        HighlightHex = HighlightHex,
        CalloutKind = CalloutKind,
        ChecklistItems = ChecklistItems.Select(i => new MnoteChecklistItem
        {
            Id = i.Id,
            Text = i.Text,
            IsChecked = i.IsChecked
        }).ToList(),
        Table = Table?.DeepClone(),
        ImageAssetId = ImageAssetId,
        ImageWidth = ImageWidth,
        ImageAlignment = ImageAlignment,
        ImageOffsetX = ImageOffsetX,
        ImageOffsetY = ImageOffsetY,
        ImageCaption = ImageCaption,
        Shape = Shape?.DeepClone(),
        Divider = Divider?.DeepClone(),
        SpacerHeight = SpacerHeight
    };
}

public sealed class MnoteChecklistItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("checked")]
    public bool IsChecked { get; set; }
}

public sealed class MnoteTableStyle
{
    [JsonPropertyName("headerBg")]
    public string? HeaderBgHex { get; set; }

    [JsonPropertyName("headerText")]
    public string? HeaderTextHex { get; set; }

    [JsonPropertyName("cellBg")]
    public string? CellBgHex { get; set; }

    [JsonPropertyName("altRowBg")]
    public string? AltRowBgHex { get; set; }

    [JsonPropertyName("textColor")]
    public string? TextColorHex { get; set; }

    [JsonPropertyName("borderColor")]
    public string? BorderColorHex { get; set; }

    [JsonPropertyName("borderThickness")]
    public double BorderThickness { get; set; } = 1;

    [JsonPropertyName("showBorders")]
    public bool ShowBorders { get; set; } = true;

    [JsonPropertyName("stripedRows")]
    public bool StripedRows { get; set; }

    [JsonPropertyName("cellAlign")]
    public string CellAlignment { get; set; } = "Left";

    [JsonPropertyName("cellPadding")]
    public double CellPadding { get; set; } = 8;

    public MnoteTableStyle DeepClone() => new()
    {
        HeaderBgHex = HeaderBgHex,
        HeaderTextHex = HeaderTextHex,
        CellBgHex = CellBgHex,
        AltRowBgHex = AltRowBgHex,
        TextColorHex = TextColorHex,
        BorderColorHex = BorderColorHex,
        BorderThickness = BorderThickness,
        ShowBorders = ShowBorders,
        StripedRows = StripedRows,
        CellAlignment = CellAlignment,
        CellPadding = CellPadding
    };
}

public sealed class MnoteTableData
{
    [JsonPropertyName("hasHeaderRow")]
    public bool HasHeaderRow { get; set; } = true;

    [JsonPropertyName("style")]
    public MnoteTableStyle Style { get; set; } = new();

    [JsonPropertyName("rows")]
    public List<List<string>> Rows { get; set; } = [];

    public int RowCount => Rows.Count;
    public int ColumnCount => Rows.Count > 0 ? Rows.Max(r => r.Count) : 0;

    public static MnoteTableData CreateDefault(int rows = 3, int columns = 3)
    {
        var data = new MnoteTableData { HasHeaderRow = true, Style = new MnoteTableStyle() };
        for (int r = 0; r < rows; r++)
        {
            var row = new List<string>();
            for (int c = 0; c < columns; c++)
                row.Add(r == 0 ? $"Column {c + 1}" : string.Empty);
            data.Rows.Add(row);
        }
        return data;
    }

    public void EnsureRectangular()
    {
        Style ??= new MnoteTableStyle();
        int cols = Math.Max(1, ColumnCount);
        foreach (var row in Rows)
        {
            while (row.Count < cols)
                row.Add(string.Empty);
        }
    }

    public void AddRow()
    {
        int cols = Math.Max(1, ColumnCount);
        Rows.Add(Enumerable.Repeat(string.Empty, cols).ToList());
    }

    public void RemoveLastRow()
    {
        if (Rows.Count > 1)
            Rows.RemoveAt(Rows.Count - 1);
    }

    public void AddColumn()
    {
        if (Rows.Count == 0)
        {
            Rows.Add([HasHeaderRow ? "Column 1" : string.Empty]);
            return;
        }
        int colIdx = ColumnCount + 1;
        for (int r = 0; r < Rows.Count; r++)
            Rows[r].Add(r == 0 && HasHeaderRow ? $"Column {colIdx}" : string.Empty);
    }

    public void RemoveLastColumn()
    {
        EnsureRectangular();
        if (ColumnCount > 1)
        {
            foreach (var row in Rows)
                row.RemoveAt(row.Count - 1);
        }
    }

    public MnoteTableData DeepClone() => new()
    {
        HasHeaderRow = HasHeaderRow,
        Style = (Style ?? new MnoteTableStyle()).DeepClone(),
        Rows = Rows.Select(r => new List<string>(r)).ToList()
    };
}

public sealed class MnoteShapeData
{
    [JsonPropertyName("kind")]
    public MnoteShapeKind Kind { get; set; } = MnoteShapeKind.RoundedRectangle;

    [JsonPropertyName("fillColor")]
    public string FillColorHex { get; set; } = "#FF8C1A";

    [JsonPropertyName("strokeColor")]
    public string StrokeColorHex { get; set; } = "#D95D00";

    [JsonPropertyName("strokeWidth")]
    public double StrokeWidth { get; set; } = 2;

    [JsonPropertyName("opacity")]
    public double Opacity { get; set; } = 1.0;

    [JsonPropertyName("dropShadow")]
    public bool DropShadow { get; set; } = true;

    [JsonPropertyName("shadowDepth")]
    public double ShadowDepth { get; set; } = 6;

    [JsonPropertyName("cornerRadius")]
    public double CornerRadius { get; set; } = 12;

    [JsonPropertyName("rotation")]
    public double RotationDegrees { get; set; }

    [JsonPropertyName("width")]
    public double Width { get; set; } = 280;

    [JsonPropertyName("height")]
    public double Height { get; set; } = 120;

    [JsonPropertyName("alignment")]
    public string Alignment { get; set; } = "Center";

    [JsonPropertyName("offsetX")]
    public double OffsetX { get; set; }

    [JsonPropertyName("offsetY")]
    public double OffsetY { get; set; }

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("textColor")]
    public string TextColorHex { get; set; } = "#FFFFFF";

    public MnoteShapeData DeepClone() => new()
    {
        Kind = Kind,
        FillColorHex = FillColorHex,
        StrokeColorHex = StrokeColorHex,
        StrokeWidth = StrokeWidth,
        Opacity = Opacity,
        DropShadow = DropShadow,
        ShadowDepth = ShadowDepth,
        CornerRadius = CornerRadius,
        RotationDegrees = RotationDegrees,
        Width = Width,
        Height = Height,
        Alignment = Alignment,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        Label = Label,
        TextColorHex = TextColorHex
    };
}

public sealed class MnoteDividerData
{
    [JsonPropertyName("style")]
    public MnoteDividerStyle Style { get; set; } = MnoteDividerStyle.Solid;

    [JsonPropertyName("color")]
    public string? ColorHex { get; set; }

    [JsonPropertyName("thickness")]
    public double Thickness { get; set; } = 1.5;

    public MnoteDividerData DeepClone() => new()
    {
        Style = Style,
        ColorHex = ColorHex,
        Thickness = Thickness
    };
}

public sealed class MnoteAssetManifestItem
{
    [JsonPropertyName("assetId")]
    public string AssetId { get; set; } = string.Empty;

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("mimeType")]
    public string MimeType { get; set; } = "image/png";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }
}

public sealed class MnoteManifest
{
    [JsonPropertyName("format")]
    public string Format { get; set; } = "MangoNotepad.Mnote";

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = MnoteDocument.CurrentSchemaVersion;

    [JsonPropertyName("documentId")]
    public string DocumentId { get; set; } = string.Empty;

    [JsonPropertyName("appVersion")]
    public string AppVersion { get; set; } = "26.12.25";

    [JsonPropertyName("documentSha256")]
    public string DocumentSha256 { get; set; } = string.Empty;

    [JsonPropertyName("savedAt")]
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;
}
