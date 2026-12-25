using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using MangoNotepad.Core.Models;

namespace MangoNotepad.Core.Formats;

/// <summary>
/// Pure-C# exporters for Markdown (.md), Word OOXML (.docx), and PDF 1.4 (.pdf).
/// Zero third-party heavyweight dependencies; produces standards-compliant files
/// that open cleanly in Word, LibreOffice, Google Docs, Edge, and Chrome.
/// </summary>
public static class DocumentExporters
{
    // ------------------------------------------------------------------
    // 1. MARKDOWN (.md)
    // ------------------------------------------------------------------
    public static string ExportMarkdown(MnoteDocument doc)
    {
        var sb = new StringBuilder();
        int numCounter = 0;

        foreach (var block in doc.Blocks)
        {
            if (block.Type != MnoteBlockType.NumberedList)
                numCounter = 0;

            switch (block.Type)
            {
                case MnoteBlockType.Title:
                    sb.AppendLine($"# {block.PlainText}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Subtitle:
                    sb.AppendLine($"*{block.PlainText}*");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Heading1:
                    sb.AppendLine($"# {block.PlainText}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Heading2:
                    sb.AppendLine($"## {block.PlainText}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Heading3:
                    sb.AppendLine($"### {block.PlainText}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.BulletList:
                    sb.AppendLine($"- {block.PlainText}");
                    break;
                case MnoteBlockType.NumberedList:
                    numCounter++;
                    sb.AppendLine($"{numCounter}. {block.PlainText}");
                    break;
                case MnoteBlockType.Checklist:
                    foreach (var item in block.ChecklistItems)
                        sb.AppendLine($"- [{(item.IsChecked ? "x" : " ")}] {item.Text}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Quote:
                    foreach (var line in (block.PlainText ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
                        sb.AppendLine($"> {line}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Callout:
                    sb.AppendLine($"> **{block.CalloutKind.ToString().ToUpperInvariant()}:** {block.PlainText}");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.CodeBlock:
                    sb.AppendLine("```");
                    sb.AppendLine(block.PlainText);
                    sb.AppendLine("```");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Table when block.Table is not null:
                    block.Table.EnsureRectangular();
                    if (block.Table.Rows.Count > 0)
                    {
                        var header = block.Table.Rows[0];
                        sb.AppendLine($"| {string.Join(" | ", header.Select(EscapeMdCell))} |");
                        sb.AppendLine($"| {string.Join(" | ", header.Select(_ => "---"))} |");
                        for (int r = 1; r < block.Table.Rows.Count; r++)
                            sb.AppendLine($"| {string.Join(" | ", block.Table.Rows[r].Select(EscapeMdCell))} |");
                        sb.AppendLine();
                    }
                    break;
                case MnoteBlockType.Image:
                    var asset = doc.Assets.FirstOrDefault(a => a.AssetId == block.ImageAssetId);
                    string alt = string.IsNullOrWhiteSpace(block.ImageCaption) ? "image" : block.ImageCaption;
                    sb.AppendLine($"![{alt}]({asset?.FileName ?? "image.png"})");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Shape when block.Shape is not null:
                    if (!string.IsNullOrWhiteSpace(block.Shape.Label))
                    {
                        sb.AppendLine($"[{block.Shape.Kind}: {block.Shape.Label}]");
                        sb.AppendLine();
                    }
                    break;
                case MnoteBlockType.Divider:
                    sb.AppendLine("---");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.PageBreak:
                    sb.AppendLine();
                    sb.AppendLine("<!-- pagebreak -->");
                    sb.AppendLine();
                    break;
                case MnoteBlockType.Spacer:
                    sb.AppendLine();
                    break;
                default:
                    sb.AppendLine(block.PlainText ?? string.Empty);
                    sb.AppendLine();
                    break;
            }
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string EscapeMdCell(string? text) =>
        (text ?? string.Empty).Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

    // ------------------------------------------------------------------
    // 2. WORD OOXML (.docx)
    // ------------------------------------------------------------------
    public static byte[] ExportDocxBytes(MnoteDocument doc)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";

        var rels = new List<(string Id, string Type, string Target)>();
        var mediaFiles = new List<(string ZipPath, byte[] Bytes)>();
        var contentTypesExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int relCounter = 2;

        var body = new XElement(w + "body");

        foreach (var block in doc.Blocks)
        {
            switch (block.Type)
            {
                case MnoteBlockType.PageBreak:
                    body.Add(new XElement(w + "p",
                        new XElement(w + "r", new XElement(w + "br", new XAttribute(w + "type", "page")))));
                    break;

                case MnoteBlockType.Divider:
                    body.Add(new XElement(w + "p",
                        new XElement(w + "pPr",
                            new XElement(w + "pBdr",
                                new XElement(w + "bottom",
                                    new XAttribute(w + "val", block.Divider?.Style == MnoteDividerStyle.Dashed ? "dashed" :
                                        block.Divider?.Style == MnoteDividerStyle.Dotted ? "dotted" :
                                        block.Divider?.Style == MnoteDividerStyle.Double ? "double" : "single"),
                                    new XAttribute(w + "sz", Math.Max(4, (int)((block.Divider?.Thickness ?? 1.5) * 4))),
                                    new XAttribute(w + "space", 4),
                                    new XAttribute(w + "color", CleanHex(block.Divider?.ColorHex, "BFBFBF")))))));
                    break;

                case MnoteBlockType.Spacer:
                    body.Add(new XElement(w + "p",
                        new XElement(w + "pPr",
                            new XElement(w + "spacing", new XAttribute(w + "after", (int)(block.SpacerHeight * 20))))));
                    break;

                case MnoteBlockType.Checklist:
                    foreach (var item in block.ChecklistItems)
                    {
                        string mark = item.IsChecked ? "☑ " : "☐ ";
                        body.Add(BuildDocxParagraph(w, mark + item.Text, 11, false, false, false, item.IsChecked, null, null, null));
                    }
                    break;

                case MnoteBlockType.Table when block.Table is not null:
                    body.Add(BuildDocxTable(w, block.Table));
                    body.Add(new XElement(w + "p"));
                    break;

                case MnoteBlockType.Image when !string.IsNullOrEmpty(block.ImageAssetId) && doc.AssetBytes.TryGetValue(block.ImageAssetId, out var imgBytes):
                    {
                        var asset = doc.Assets.FirstOrDefault(a => a.AssetId == block.ImageAssetId);
                        string ext = Path.GetExtension(asset?.FileName ?? ".png").TrimStart('.').ToLowerInvariant();
                        if (string.IsNullOrEmpty(ext)) ext = "png";
                        contentTypesExt.Add(ext);
                        string rId = $"rId{relCounter++}";
                        string mediaName = $"image_{relCounter}.{ext}";
                        mediaFiles.Add(($"word/media/{mediaName}", imgBytes));
                        rels.Add((rId, "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", $"media/{mediaName}"));

                        long cx = (long)(Math.Clamp(block.ImageWidth, 80, 620) * 9525);
                        long cy = (long)(cx * 0.65);

                        var drawP = new XElement(w + "p",
                            new XElement(w + "pPr", new XElement(w + "jc", new XAttribute(w + "val", MapJc(block.ImageAlignment)))),
                            new XElement(w + "r",
                                new XElement(w + "drawing",
                                    new XElement(wp + "inline",
                                        new XElement(wp + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy)),
                                        new XElement(wp + "docPr", new XAttribute("id", relCounter), new XAttribute("name", mediaName)),
                                        new XElement(a + "graphic",
                                            new XElement(a + "graphicData",
                                                new XAttribute("uri", "http://schemas.openxmlformats.org/drawingml/2006/picture"),
                                                new XElement(pic + "pic",
                                                    new XElement(pic + "nvPicPr",
                                                        new XElement(pic + "cNvPr", new XAttribute("id", 0), new XAttribute("name", mediaName)),
                                                        new XElement(pic + "cNvPicPr")),
                                                    new XElement(pic + "blipFill",
                                                        new XElement(a + "blip", new XAttribute(r + "embed", rId)),
                                                        new XElement(a + "stretch", new XElement(a + "fillRect"))),
                                                    new XElement(pic + "spPr",
                                                        new XElement(a + "xfrm",
                                                            new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                                                            new XElement(a + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                                                        new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))))))))));
                        body.Add(drawP);
                        if (!string.IsNullOrWhiteSpace(block.ImageCaption))
                            body.Add(BuildDocxParagraph(w, block.ImageCaption, 9.5, false, true, false, false, "666666", null, block.ImageAlignment));
                        break;
                    }

                case MnoteBlockType.Callout:
                    string cHex = block.CalloutKind switch
                    {
                        MnoteCalloutKind.Tip => "E8F5E9",
                        MnoteCalloutKind.Warning => "FFF4E5",
                        MnoteCalloutKind.Important => "FDECEA",
                        _ => "E8F1FB"
                    };
                    string bHex = block.CalloutKind switch
                    {
                        MnoteCalloutKind.Tip => "2E7D32",
                        MnoteCalloutKind.Warning => "ED6C02",
                        MnoteCalloutKind.Important => "C42B1C",
                        _ => "0078D4"
                    };
                    body.Add(new XElement(w + "p",
                        new XElement(w + "pPr",
                            new XElement(w + "shd", new XAttribute(w + "val", "clear"), new XAttribute(w + "fill", cHex)),
                            new XElement(w + "pBdr",
                                new XElement(w + "left", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 18), new XAttribute(w + "space", 8), new XAttribute(w + "color", bHex)))),
                        new XElement(w + "r",
                            new XElement(w + "rPr", new XElement(w + "b")),
                            new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), $"{block.CalloutKind}: ")),
                        new XElement(w + "r",
                            new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), block.PlainText ?? string.Empty))));
                    break;

                case MnoteBlockType.Quote:
                    body.Add(new XElement(w + "p",
                        new XElement(w + "pPr",
                            new XElement(w + "ind", new XAttribute(w + "left", 420)),
                            new XElement(w + "pBdr",
                                new XElement(w + "left", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 16), new XAttribute(w + "space", 8), new XAttribute(w + "color", "FF8C1A")))),
                        new XElement(w + "r",
                            new XElement(w + "rPr", new XElement(w + "i"), new XElement(w + "color", new XAttribute(w + "val", "555555"))),
                            new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), block.PlainText ?? string.Empty))));
                    break;

                case MnoteBlockType.CodeBlock:
                    body.Add(new XElement(w + "p",
                        new XElement(w + "pPr",
                            new XElement(w + "shd", new XAttribute(w + "val", "clear"), new XAttribute(w + "fill", "F2F2F2"))),
                        new XElement(w + "r",
                            new XElement(w + "rPr",
                                new XElement(w + "rFonts", new XAttribute(w + "ascii", "Consolas"), new XAttribute(w + "hAnsi", "Consolas")),
                                new XElement(w + "sz", new XAttribute(w + "val", 20))),
                            new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), block.PlainText ?? string.Empty))));
                    break;

                case MnoteBlockType.Shape when block.Shape is not null:
                    body.Add(new XElement(w + "p",
                        new XElement(w + "pPr",
                            new XElement(w + "jc", new XAttribute(w + "val", MapJc(block.Shape.Alignment))),
                            new XElement(w + "shd", new XAttribute(w + "val", "clear"), new XAttribute(w + "fill", CleanHex(block.Shape.FillColorHex, "FF8C1A"))),
                            new XElement(w + "pBdr",
                                new XElement(w + "top", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 8), new XAttribute(w + "color", CleanHex(block.Shape.StrokeColorHex, "D95D00"))),
                                new XElement(w + "left", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 8), new XAttribute(w + "color", CleanHex(block.Shape.StrokeColorHex, "D95D00"))),
                                new XElement(w + "bottom", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 8), new XAttribute(w + "color", CleanHex(block.Shape.StrokeColorHex, "D95D00"))),
                                new XElement(w + "right", new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 8), new XAttribute(w + "color", CleanHex(block.Shape.StrokeColorHex, "D95D00"))))),
                        new XElement(w + "r",
                            new XElement(w + "rPr",
                                new XElement(w + "color", new XAttribute(w + "val", CleanHex(block.Shape.TextColorHex, "FFFFFF"))),
                                new XElement(w + "b")),
                            new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"),
                                string.IsNullOrWhiteSpace(block.Shape.Label) ? $"[{block.Shape.Kind}]" : block.Shape.Label))));
                    break;

                default:
                    double sz = block.FontSize ?? block.Type switch
                    {
                        MnoteBlockType.Title => 28,
                        MnoteBlockType.Subtitle => 15,
                        MnoteBlockType.Heading1 => 22,
                        MnoteBlockType.Heading2 => 17,
                        MnoteBlockType.Heading3 => 14,
                        _ => 11
                    };
                    bool isBold = block.Type is MnoteBlockType.Title or MnoteBlockType.Heading1 or MnoteBlockType.Heading2 or MnoteBlockType.Heading3
                        || (!string.IsNullOrEmpty(block.RtfContent) && block.RtfContent.Contains(@"\b "));
                    bool isItalic = block.Type == MnoteBlockType.Subtitle
                        || (!string.IsNullOrEmpty(block.RtfContent) && block.RtfContent.Contains(@"\i "));
                    bool isUnder = !string.IsNullOrEmpty(block.RtfContent) && block.RtfContent.Contains(@"\ul ");
                    bool isStrike = !string.IsNullOrEmpty(block.RtfContent) && block.RtfContent.Contains(@"\strike ");
                    string prefix = block.Type == MnoteBlockType.BulletList ? "• " : string.Empty;
                    body.Add(BuildDocxParagraph(w, prefix + (block.PlainText ?? string.Empty), sz, isBold, isItalic, isUnder, isStrike, block.TextColorHex, block.FontFamily, block.TextAlign));
                    break;
            }
        }

        // Page setup (US Letter, 0.75" margins)
        body.Add(new XElement(w + "sectPr",
            new XElement(w + "pgSz", new XAttribute(w + "w", 12240), new XAttribute(w + "h", 15840)),
            new XElement(w + "pgMar",
                new XAttribute(w + "top", 1080), new XAttribute(w + "right", 1080),
                new XAttribute(w + "bottom", 1080), new XAttribute(w + "left", 1080))));

        var docXml = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(w + "document",
                new XAttribute(XNamespace.Xmlns + "w", w),
                new XAttribute(XNamespace.Xmlns + "r", r),
                new XAttribute(XNamespace.Xmlns + "wp", wp),
                new XAttribute(XNamespace.Xmlns + "a", a),
                new XAttribute(XNamespace.Xmlns + "pic", pic),
                body));

        XNamespace ctNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        var typesEl = new XElement(ctNs + "Types",
            new XElement(ctNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ctNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ctNs + "Override", new XAttribute("PartName", "/word/document.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")));
        foreach (var ext in contentTypesExt)
        {
            string mime = ext switch { "jpg" or "jpeg" => "image/jpeg", "gif" => "image/gif", "bmp" => "image/bmp", _ => "image/png" };
            typesEl.Add(new XElement(ctNs + "Default", new XAttribute("Extension", ext), new XAttribute("ContentType", mime)));
        }

        XNamespace relNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        var rootRels = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(relNs + "Relationships",
                new XElement(relNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "word/document.xml"))));

        var docRelsEl = new XElement(relNs + "Relationships");
        foreach (var (id, type, target) in rels)
            docRelsEl.Add(new XElement(relNs + "Relationship", new XAttribute("Id", id), new XAttribute("Type", type), new XAttribute("Target", target)));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXml(zip, "[Content_Types].xml", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), typesEl));
            WriteXml(zip, "_rels/.rels", rootRels);
            WriteXml(zip, "word/document.xml", docXml);
            WriteXml(zip, "word/_rels/document.xml.rels", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), docRelsEl));
            foreach (var (path, bytes) in mediaFiles)
            {
                var entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
                using var es = entry.Open();
                es.Write(bytes, 0, bytes.Length);
            }
        }
        return ms.ToArray();
    }

    private static XElement BuildDocxParagraph(
        XNamespace w, string text, double sizePt, bool bold, bool italic, bool underline, bool strike,
        string? colorHex, string? fontFamily, string? align)
    {
        var rPr = new XElement(w + "rPr",
            new XElement(w + "sz", new XAttribute(w + "val", (int)Math.Round(sizePt * 2))));
        if (!string.IsNullOrWhiteSpace(fontFamily))
            rPr.Add(new XElement(w + "rFonts", new XAttribute(w + "ascii", fontFamily), new XAttribute(w + "hAnsi", fontFamily)));
        if (bold) rPr.Add(new XElement(w + "b"));
        if (italic) rPr.Add(new XElement(w + "i"));
        if (underline) rPr.Add(new XElement(w + "u", new XAttribute(w + "val", "single")));
        if (strike) rPr.Add(new XElement(w + "strike"));
        if (!string.IsNullOrWhiteSpace(colorHex))
            rPr.Add(new XElement(w + "color", new XAttribute(w + "val", CleanHex(colorHex, "000000"))));

        var pPr = new XElement(w + "pPr");
        if (!string.IsNullOrWhiteSpace(align))
            pPr.Add(new XElement(w + "jc", new XAttribute(w + "val", MapJc(align))));

        return new XElement(w + "p", pPr,
            new XElement(w + "r", rPr,
                new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
    }

    private static XElement BuildDocxTable(XNamespace w, MnoteTableData table)
    {
        table.EnsureRectangular();
        var st = table.Style ?? new MnoteTableStyle();
        string bdrHex = CleanHex(st.BorderColorHex, "BFBFBF");
        string bdrVal = st.ShowBorders ? "single" : "none";
        int bdrSz = Math.Max(4, (int)Math.Round(st.BorderThickness * 6));

        var tbl = new XElement(w + "tbl",
            new XElement(w + "tblPr",
                new XElement(w + "tblW", new XAttribute(w + "w", 9800), new XAttribute(w + "type", "dxa")),
                new XElement(w + "tblBorders",
                    new XElement(w + "top", new XAttribute(w + "val", bdrVal), new XAttribute(w + "sz", bdrSz), new XAttribute(w + "color", bdrHex)),
                    new XElement(w + "left", new XAttribute(w + "val", bdrVal), new XAttribute(w + "sz", bdrSz), new XAttribute(w + "color", bdrHex)),
                    new XElement(w + "bottom", new XAttribute(w + "val", bdrVal), new XAttribute(w + "sz", bdrSz), new XAttribute(w + "color", bdrHex)),
                    new XElement(w + "right", new XAttribute(w + "val", bdrVal), new XAttribute(w + "sz", bdrSz), new XAttribute(w + "color", bdrHex)),
                    new XElement(w + "insideH", new XAttribute(w + "val", bdrVal), new XAttribute(w + "sz", bdrSz), new XAttribute(w + "color", bdrHex)),
                    new XElement(w + "insideV", new XAttribute(w + "val", bdrVal), new XAttribute(w + "sz", bdrSz), new XAttribute(w + "color", bdrHex)))));

        for (int r = 0; r < table.Rows.Count; r++)
        {
            var tr = new XElement(w + "tr");
            bool isHeader = r == 0 && table.HasHeaderRow;
            string? bg = isHeader
                ? CleanHex(st.HeaderBgHex, "F0F0F0")
                : (st.StripedRows && r % 2 == 0 ? CleanHex(st.AltRowBgHex, "F8F8F8") : (string.IsNullOrEmpty(st.CellBgHex) ? null : CleanHex(st.CellBgHex, "FFFFFF")));
            string? fg = isHeader ? st.HeaderTextHex ?? st.TextColorHex : st.TextColorHex;

            foreach (var cellText in table.Rows[r])
            {
                var tcPr = new XElement(w + "tcPr");
                if (!string.IsNullOrEmpty(bg))
                    tcPr.Add(new XElement(w + "shd", new XAttribute(w + "val", "clear"), new XAttribute(w + "fill", bg)));

                tr.Add(new XElement(w + "tc", tcPr,
                    BuildDocxParagraph(w, cellText ?? string.Empty, 10.5, isHeader, false, false, false, fg, null, st.CellAlignment)));
            }
            tbl.Add(tr);
        }
        return tbl;
    }

    private static string MapJc(string? align) => (align ?? "Left").ToLowerInvariant() switch
    {
        "center" => "center",
        "right" => "right",
        "justify" => "both",
        _ => "left"
    };

    private static void WriteXml(ZipArchive zip, string path, XDocument doc)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var es = entry.Open();
        doc.Save(es);
    }

    // ------------------------------------------------------------------
    // 3. SELF-CONTAINED PDF 1.4 (.pdf)
    // ------------------------------------------------------------------
    public static byte[] ExportPdfBytes(MnoteDocument doc)
    {
        const double pageW = 612; // US Letter 8.5in * 72
        const double pageH = 792; // US Letter 11in * 72
        const double margin = 50;
        const double contentW = pageW - margin * 2;

        var pages = new List<StringBuilder>();
        var current = new StringBuilder();
        pages.Add(current);
        double y = pageH - margin;

        void NewPage()
        {
            current = new StringBuilder();
            pages.Add(current);
            y = pageH - margin;
        }

        void EnsureSpace(double needed)
        {
            if (y - needed < margin)
                NewPage();
        }

        void DrawTextLine(string text, double x, double baselineY, string fontKey, double fontSize, (double R, double G, double B) rgb)
        {
            current.AppendFormat(CultureInfo.InvariantCulture,
                "BT /{0} {1:0.##} Tf {2:0.###} {3:0.###} {4:0.###} rg 1 0 0 1 {5:0.##} {6:0.##} Tm ({7}) Tj ET\n",
                fontKey, fontSize, rgb.R, rgb.G, rgb.B, x, baselineY, EscapePdfText(text));
        }

        foreach (var block in doc.Blocks)
        {
            switch (block.Type)
            {
                case MnoteBlockType.PageBreak:
                    NewPage();
                    break;

                case MnoteBlockType.Spacer:
                    y -= Math.Max(6, block.SpacerHeight * 0.75);
                    if (y < margin) NewPage();
                    break;

                case MnoteBlockType.Divider:
                    EnsureSpace(16);
                    var dc = HexToRgb(block.Divider?.ColorHex, (0.7, 0.7, 0.7));
                    current.AppendFormat(CultureInfo.InvariantCulture,
                        "q {0:0.###} {1:0.###} {2:0.###} RG {3:0.##} w ",
                        dc.R, dc.G, dc.B, Math.Max(0.5, block.Divider?.Thickness ?? 1.0));
                    if (block.Divider?.Style == MnoteDividerStyle.Dashed) current.Append("[5 3] 0 d ");
                    else if (block.Divider?.Style == MnoteDividerStyle.Dotted) current.Append("[1 2] 0 d ");
                    current.AppendFormat(CultureInfo.InvariantCulture,
                        "{0:0.##} {1:0.##} m {2:0.##} {1:0.##} l S Q\n", margin, y - 6, pageW - margin);
                    y -= 16;
                    break;

                case MnoteBlockType.Table when block.Table is not null:
                    {
                        block.Table.EnsureRectangular();
                        int cols = Math.Max(1, block.Table.ColumnCount);
                        double colW = contentW / cols;
                        double rowH = 22;
                        var st = block.Table.Style ?? new MnoteTableStyle();
                        var bdr = HexToRgb(st.BorderColorHex, (0.75, 0.75, 0.75));

                        for (int r = 0; r < block.Table.Rows.Count; r++)
                        {
                            EnsureSpace(rowH + 4);
                            bool isHeader = r == 0 && block.Table.HasHeaderRow;
                            string? fillHex = isHeader ? (st.HeaderBgHex ?? "#EFEFEF")
                                : (st.StripedRows && r % 2 == 0 ? (st.AltRowBgHex ?? "#F7F7F7") : st.CellBgHex);

                            for (int c = 0; c < cols; c++)
                            {
                                double cx = margin + c * colW;
                                double cy = y - rowH;
                                if (!string.IsNullOrWhiteSpace(fillHex))
                                {
                                    var fc = HexToRgb(fillHex, (1, 1, 1));
                                    current.AppendFormat(CultureInfo.InvariantCulture,
                                        "q {0:0.###} {1:0.###} {2:0.###} rg {3:0.##} {4:0.##} {5:0.##} {6:0.##} re f Q\n",
                                        fc.R, fc.G, fc.B, cx, cy, colW, rowH);
                                }
                                if (st.ShowBorders)
                                {
                                    current.AppendFormat(CultureInfo.InvariantCulture,
                                        "q {0:0.###} {1:0.###} {2:0.###} RG {3:0.##} w {4:0.##} {5:0.##} {6:0.##} {7:0.##} re S Q\n",
                                        bdr.R, bdr.G, bdr.B, Math.Max(0.5, st.BorderThickness * 0.75), cx, cy, colW, rowH);
                                }
                                string val = block.Table.Rows[r][c] ?? string.Empty;
                                int maxCh = Math.Max(4, (int)(colW / 5.6));
                                if (val.Length > maxCh) val = val[..(maxCh - 1)] + "…";
                                var tc = HexToRgb(isHeader ? st.HeaderTextHex ?? st.TextColorHex : st.TextColorHex, (0.1, 0.1, 0.1));
                                DrawTextLine(val, cx + 5, cy + 7, isHeader ? "F2" : "F1", 9.5, tc);
                            }
                            y -= rowH;
                        }
                        y -= 10;
                        break;
                    }

                case MnoteBlockType.Checklist:
                    foreach (var item in block.ChecklistItems)
                    {
                        EnsureSpace(16);
                        current.AppendFormat(CultureInfo.InvariantCulture,
                            "q 0.3 0.3 0.3 RG 0.8 w {0:0.##} {1:0.##} 9 9 re S Q\n", margin, y - 10);
                        if (item.IsChecked)
                        {
                            current.AppendFormat(CultureInfo.InvariantCulture,
                                "q 1.0 0.48 0.05 RG 1.4 w {0:0.##} {1:0.##} m {2:0.##} {3:0.##} l {4:0.##} {5:0.##} l S Q\n",
                                margin + 1.5, y - 5.5, margin + 3.8, y - 8.5, margin + 7.5, y - 2.5);
                        }
                        DrawTextLine(item.Text, margin + 15, y - 9.5, "F1", 10.5, item.IsChecked ? (0.45, 0.45, 0.45) : (0.1, 0.1, 0.1));
                        y -= 16;
                    }
                    y -= 6;
                    break;

                case MnoteBlockType.Shape when block.Shape is not null:
                    {
                        double sw = Math.Clamp(block.Shape.Width * 0.65, 60, contentW);
                        double sh = Math.Clamp(block.Shape.Height * 0.65, 28, 180);
                        EnsureSpace(sh + 12);
                        double sx = block.Shape.Alignment.Equals("Left", StringComparison.OrdinalIgnoreCase)
                            ? margin
                            : block.Shape.Alignment.Equals("Right", StringComparison.OrdinalIgnoreCase)
                                ? pageW - margin - sw
                                : margin + (contentW - sw) / 2;
                        double sy = y - sh;
                        var fc = HexToRgb(block.Shape.FillColorHex, (1, 0.55, 0.1));
                        var sc = HexToRgb(block.Shape.StrokeColorHex, (0.85, 0.36, 0));
                        current.AppendFormat(CultureInfo.InvariantCulture,
                            "q {0:0.###} {1:0.###} {2:0.###} rg {3:0.###} {4:0.###} {5:0.###} RG {6:0.##} w {7:0.##} {8:0.##} {9:0.##} {10:0.##} re B Q\n",
                            fc.R, fc.G, fc.B, sc.R, sc.G, sc.B, Math.Max(0.5, block.Shape.StrokeWidth * 0.75), sx, sy, sw, sh);
                        if (!string.IsNullOrWhiteSpace(block.Shape.Label))
                        {
                            var tc = HexToRgb(block.Shape.TextColorHex, (1, 1, 1));
                            DrawTextLine(block.Shape.Label, sx + 10, sy + sh / 2 - 4, "F2", 11, tc);
                        }
                        y -= sh + 10;
                        break;
                    }

                case MnoteBlockType.Image:
                    EnsureSpace(24);
                    string cap = string.IsNullOrWhiteSpace(block.ImageCaption) ? "[Embedded Image]" : $"[Image: {block.ImageCaption}]";
                    DrawTextLine(cap, margin, y - 11, "F3", 9.5, (0.4, 0.4, 0.4));
                    y -= 20;
                    break;

                default:
                    {
                        double fs = block.Type switch
                        {
                            MnoteBlockType.Title => 24,
                            MnoteBlockType.Subtitle => 13,
                            MnoteBlockType.Heading1 => 18,
                            MnoteBlockType.Heading2 => 14.5,
                            MnoteBlockType.Heading3 => 12.5,
                            MnoteBlockType.CodeBlock => 9.5,
                            _ => Math.Clamp((block.FontSize ?? 11) * 0.82, 8, 28)
                        };
                        string fk = block.Type switch
                        {
                            MnoteBlockType.Title or MnoteBlockType.Heading1 or MnoteBlockType.Heading2 or MnoteBlockType.Heading3 => "F2",
                            MnoteBlockType.Subtitle or MnoteBlockType.Quote => "F3",
                            MnoteBlockType.CodeBlock => "F4",
                            _ => "F1"
                        };
                        string prefix = block.Type == MnoteBlockType.BulletList ? "- "
                            : block.Type == MnoteBlockType.Callout ? $"[{block.CalloutKind}] "
                            : block.Type == MnoteBlockType.Quote ? "| " : string.Empty;
                        var color = HexToRgb(block.TextColorHex, block.Type == MnoteBlockType.Quote ? (0.35, 0.35, 0.35) : (0.1, 0.1, 0.1));
                        int maxChars = Math.Max(20, (int)(contentW / (fs * 0.54)));
                        var lines = WrapLines(prefix + (block.PlainText ?? string.Empty), maxChars);
                        double lineH = fs * 1.42;

                        if (block.Type == MnoteBlockType.Callout || block.Type == MnoteBlockType.CodeBlock)
                        {
                            double boxH = Math.Max(18, lines.Count * lineH + 10);
                            EnsureSpace(boxH + 4);
                            (double R, double G, double B) bg = block.Type == MnoteBlockType.CodeBlock ? (0.95, 0.95, 0.95) : (0.93, 0.96, 0.99);
                            current.AppendFormat(CultureInfo.InvariantCulture,
                                "q {0:0.###} {1:0.###} {2:0.###} rg {3:0.##} {4:0.##} {5:0.##} {6:0.##} re f Q\n",
                                bg.R, bg.G, bg.B, margin - 4, y - boxH + 4, contentW + 8, boxH);
                        }

                        foreach (var line in lines)
                        {
                            EnsureSpace(lineH + 2);
                            double x = margin;
                            if (string.Equals(block.TextAlign, "Center", StringComparison.OrdinalIgnoreCase))
                                x = margin + Math.Max(0, (contentW - line.Length * fs * 0.5) / 2);
                            else if (string.Equals(block.TextAlign, "Right", StringComparison.OrdinalIgnoreCase))
                                x = pageW - margin - Math.Min(contentW, line.Length * fs * 0.5);
                            DrawTextLine(line, x, y - fs, fk, fs, color);
                            y -= lineH;
                        }
                        y -= block.Type is MnoteBlockType.Title or MnoteBlockType.Heading1 ? 8 : 4;
                        break;
                    }
            }
        }

        // Assemble minimal valid PDF 1.4 object table
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "", // placeholder for /Pages (2 0 R)
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",        // 3 = F1
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>",   // 4 = F2
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Oblique >>",// 5 = F3
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>"           // 6 = F4
        };

        var pageObjIds = new List<int>();
        foreach (var content in pages)
        {
            byte[] streamBytes = Encoding.Latin1.GetBytes(content.ToString());
            int contentId = objects.Count + 1;
            objects.Add($"<< /Length {streamBytes.Length} >>\nstream\n{content}endstream");

            int pageId = objects.Count + 1;
            pageObjIds.Add(pageId);
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R /F4 6 0 R >> >> /Contents {contentId} 0 R >>");
        }

        objects[1] = $"<< /Type /Pages /Kids [{string.Join(" ", pageObjIds.Select(id => $"{id} 0 R"))}] /Count {pageObjIds.Count} >>";

        var pdf = new StringBuilder();
        pdf.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(pdf.ToString()));
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        int xrefOffset = Encoding.Latin1.GetByteCount(pdf.ToString());
        pdf.Append($"xref\n0 {objects.Count + 1}\n");
        pdf.Append("0000000000 65535 f \n");
        for (int i = 1; i <= objects.Count; i++)
            pdf.AppendFormat(CultureInfo.InvariantCulture, "{0:D10} 00000 n \n", offsets[i]);

        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private static List<string> WrapLines(string text, int maxChars)
    {
        var result = new List<string>();
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (raw.Length <= maxChars)
            {
                result.Add(raw);
                continue;
            }
            int idx = 0;
            while (idx < raw.Length)
            {
                int len = Math.Min(maxChars, raw.Length - idx);
                if (idx + len < raw.Length)
                {
                    int space = raw.LastIndexOf(' ', idx + len, len);
                    if (space > idx) len = space - idx;
                }
                result.Add(raw.Substring(idx, len).TrimStart());
                idx += len;
                if (idx < raw.Length && raw[idx] == ' ') idx++;
            }
        }
        return result.Count == 0 ? [string.Empty] : result;
    }

    private static string EscapePdfText(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            char safe = c is >= ' ' and <= '~' ? c : (c is '•' or '·' ? '-' : c is '–' or '—' ? '-' : ' ');
            if (safe is '\\' or '(' or ')') sb.Append('\\');
            sb.Append(safe);
        }
        return sb.ToString();
    }

    private static string CleanHex(string? hex, string fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s[2..]; // strip alpha
        return s.Length == 6 ? s.ToUpperInvariant() : fallback;
    }

    private static (double R, double G, double B) HexToRgb(string? hex, (double R, double G, double B) fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s[2..];
        if (s.Length != 6) return fallback;
        try
        {
            return (
                Convert.ToInt32(s[..2], 16) / 255.0,
                Convert.ToInt32(s.Substring(2, 2), 16) / 255.0,
                Convert.ToInt32(s.Substring(4, 2), 16) / 255.0);
        }
        catch { return fallback; }
    }
}
