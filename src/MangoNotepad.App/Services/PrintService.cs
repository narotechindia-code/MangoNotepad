using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Printing;
using Windows.Graphics.Printing;
using WinRT.Interop;

namespace MangoNotepad.App.Services;

/// <summary>
/// Native Windows printing via PrintManagerInterop + PrintDocument.
/// Cleanly paginates plain text and extracted rich document text.
/// </summary>
public sealed class PrintService
{
    private readonly Window _window;
    private readonly Panel _printCanvas;
    private PrintDocument? _printDoc;
    private IPrintDocumentSource? _printDocSource;
    private readonly List<UIElement> _printPreviewPages = [];
    private string _title = "Untitled";
    private string _content = string.Empty;
    private string _fontFamily = "Cascadia Mono";
    private double _fontSize = 12;

    public PrintService(Window window, Panel printCanvas)
    {
        _window = window;
        _printCanvas = printCanvas;
    }

    public async Task PrintTextAsync(string title, string content, string fontFamily, double fontSize)
    {
        _title = string.IsNullOrWhiteSpace(title) ? "Untitled" : title;
        _content = content ?? string.Empty;
        _fontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Cascadia Mono" : fontFamily;
        _fontSize = Math.Clamp(fontSize, 8, 28);

        IntPtr hwnd = WindowNative.GetWindowHandle(_window);
        var printManager = PrintManagerInterop.GetForWindow(hwnd);
        printManager.PrintTaskRequested -= OnPrintTaskRequested;
        printManager.PrintTaskRequested += OnPrintTaskRequested;

        _printDoc = new PrintDocument();
        _printDocSource = _printDoc.DocumentSource;
        _printDoc.Paginate += OnPaginate;
        _printDoc.GetPreviewPage += OnGetPreviewPage;
        _printDoc.AddPages += OnAddPages;

        await PrintManagerInterop.ShowPrintUIForWindowAsync(hwnd);
    }

    private void OnPrintTaskRequested(PrintManager sender, PrintTaskRequestedEventArgs args)
    {
        args.Request.CreatePrintTask(_title, taskArgs =>
        {
            if (_printDocSource is not null)
                taskArgs.SetSource(_printDocSource);
        });
    }

    private void OnPaginate(object sender, PaginateEventArgs e)
    {
        _printPreviewPages.Clear();
        _printCanvas.Children.Clear();

        var pageDesc = e.PrintTaskOptions.GetPageDescription(0);
        double pageWidth = pageDesc.PageSize.Width;
        double pageHeight = pageDesc.PageSize.Height;
        double margin = 56;
        double contentHeight = Math.Max(200, pageHeight - margin * 2 - 28);
        double contentWidth = Math.Max(200, pageWidth - margin * 2);

        double lineHeight = _fontSize * 1.45;
        int linesPerPage = Math.Max(10, (int)Math.Floor(contentHeight / lineHeight));
        int approxCharsPerLine = Math.Max(30, (int)Math.Floor(contentWidth / (_fontSize * 0.62)));

        var wrappedLines = WrapText(_content, approxCharsPerLine);
        int pageCount = Math.Max(1, (int)Math.Ceiling(wrappedLines.Count / (double)linesPerPage));

        for (int p = 0; p < pageCount; p++)
        {
            var chunk = wrappedLines.Skip(p * linesPerPage).Take(linesPerPage);
            var pageGrid = new Grid
            {
                Width = pageWidth,
                Height = pageHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                Padding = new Thickness(margin)
            };
            pageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            pageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new TextBlock
            {
                Text = _title,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var body = new TextBlock
            {
                Text = string.Join(Environment.NewLine, chunk),
                FontFamily = new FontFamily(_fontFamily),
                FontSize = _fontSize,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
                TextWrapping = TextWrapping.Wrap
            };
            var footer = new TextBlock
            {
                Text = $"Page {p + 1} of {pageCount} — MangoNotepad",
                FontSize = 9,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.DimGray),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };

            Grid.SetRow(header, 0);
            Grid.SetRow(body, 1);
            Grid.SetRow(footer, 2);
            pageGrid.Children.Add(header);
            pageGrid.Children.Add(body);
            pageGrid.Children.Add(footer);

            _printCanvas.Children.Add(pageGrid);
            _printPreviewPages.Add(pageGrid);
        }

        _printCanvas.InvalidateMeasure();
        _printCanvas.UpdateLayout();
        _printDoc?.SetPreviewPageCount(_printPreviewPages.Count, PreviewPageCountType.Final);
    }

    private void OnGetPreviewPage(object sender, GetPreviewPageEventArgs e)
    {
        if (e.PageNumber >= 1 && e.PageNumber <= _printPreviewPages.Count)
        {
            _printDoc?.SetPreviewPage(e.PageNumber, _printPreviewPages[e.PageNumber - 1]);
        }
    }

    private void OnAddPages(object sender, AddPagesEventArgs e)
    {
        foreach (var page in _printPreviewPages)
            _printDoc?.AddPage(page);
        _printDoc?.AddPagesComplete();
    }

    private static List<string> WrapText(string text, int maxCharsPerLine)
    {
        var result = new List<string>();
        var rawLines = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var raw in rawLines)
        {
            if (raw.Length <= maxCharsPerLine)
            {
                result.Add(raw);
                continue;
            }
            for (int i = 0; i < raw.Length; i += maxCharsPerLine)
            {
                result.Add(raw.Substring(i, Math.Min(maxCharsPerLine, raw.Length - i)));
            }
        }
        return result;
    }
}
