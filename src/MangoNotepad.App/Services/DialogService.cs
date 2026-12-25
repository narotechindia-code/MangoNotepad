using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MangoNotepad.App.Services;

public enum UnsavedChoice
{
    Save,
    DontSave,
    Cancel
}

public static class DialogService
{
    public static async Task<StorageFile?> PickOpenDocumentAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add(".txt");
        picker.FileTypeFilter.Add(".mnote");
        picker.FileTypeFilter.Add(".md");
        picker.FileTypeFilter.Add(".log");
        picker.FileTypeFilter.Add(".json");
        picker.FileTypeFilter.Add(".csv");
        picker.FileTypeFilter.Add("*");

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return await picker.PickSingleFileAsync();
    }

    public static async Task<StorageFile?> PickOpenImageAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".bmp");
        picker.FileTypeFilter.Add(".gif");
        picker.FileTypeFilter.Add(".webp");

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return await picker.PickSingleFileAsync();
    }

    public static async Task<StorageFile?> PickSaveDocumentAsync(
        Window owner,
        string suggestedFileName,
        bool enhancedMode)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName)
        };

        if (enhancedMode)
        {
            picker.FileTypeChoices.Add("MangoNotepad Document (.mnote)", [".mnote"]);
            picker.FileTypeChoices.Add("Word Document (.docx)", [".docx"]);
            picker.FileTypeChoices.Add("PDF Document (.pdf)", [".pdf"]);
            picker.FileTypeChoices.Add("Markdown Document (.md)", [".md"]);
            picker.FileTypeChoices.Add("Text Document (.txt)", [".txt"]);
            picker.DefaultFileExtension = ".mnote";
        }
        else
        {
            picker.FileTypeChoices.Add("Text Document (.txt)", [".txt"]);
            picker.FileTypeChoices.Add("MangoNotepad Document (.mnote)", [".mnote"]);
            picker.FileTypeChoices.Add("Word Document (.docx)", [".docx"]);
            picker.FileTypeChoices.Add("PDF Document (.pdf)", [".pdf"]);
            picker.FileTypeChoices.Add("Markdown Document (.md)", [".md"]);
            picker.DefaultFileExtension = ".txt";
        }

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return await picker.PickSaveFileAsync();
    }

    public static async Task<StorageFile?> PickOpenBackupArchiveAsync(Window owner)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add(".mnbak");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return await picker.PickSingleFileAsync();
    }

    public static async Task<StorageFolder?> PickFolderAsync(Window owner)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        return await picker.PickSingleFolderAsync();
    }

    public static async Task<UnsavedChoice> ShowUnsavedChangesDialogAsync(XamlRoot xamlRoot, string documentTitle)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Do you want to save changes?",
            Content = $"Do you want to save changes to {documentTitle}?",
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Don't save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => UnsavedChoice.Save,
            ContentDialogResult.Secondary => UnsavedChoice.DontSave,
            _ => UnsavedChoice.Cancel
        };
    }

    public static async Task ShowMessageAsync(XamlRoot xamlRoot, string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close
        };
        await dialog.ShowAsync();
    }

    public static async Task<bool> ShowConfirmAsync(XamlRoot xamlRoot, string title, string message, string primaryText = "Continue")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = primaryText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
