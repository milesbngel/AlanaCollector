using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Alana;

public partial class FileTagsWindow : Window
{
    private readonly string workspace;
    private readonly FileTagsStore store;
    private readonly string? folder;
    private readonly string[]? dropTargets;
    private readonly ObservableCollection<string> tags = [];
    private string? currentFile;
    private CancellationTokenSource? loadingSuggestions;
    private bool hasEdits;
    private bool savingBatch;

    internal FileTagsWindow(string workspace, FileTagsStore store, string? folder = null)
    {
        this.workspace = ArchiveDirectory.NormalizeRoot(workspace);
        this.store = store;
        this.folder = folder;
        InitializeComponent();
        TagList.ItemsSource = tags;
        if (folder is not null)
        {
            Title = "Alana 批量添加标签";
            EditorHeading.Text = "批量添加标签";
            EditorDescription.Text = "为此文件夹的直属文件追加标签。保留原有标签，子文件夹中的文件不受影响。";
            TargetLabel.Text = "文件夹";
            FileNameText.Text = ArchiveDirectory.RelativePath(this.workspace, folder) ?? folder;
            EnableBatchEntry();
        }
        Loaded += (_, _) =>
        {
            if (TagInputRow.IsEnabled)
                FocusTagInput();
        };
    }

    internal FileTagsWindow(string workspace, FileTagsStore store, string[] targets) : this(workspace, store)
    {
        dropTargets = targets;
        Title = EditorHeading.Text = "文件标签创建";
        EditorDescription.Text = "为本批归档的文件追加同一组标签。";
        TargetLabel.Text = $"本批成功归档 · {targets.Length} 个文件";
        FileNameText.Visibility = Visibility.Collapsed;
        DropTargetList.ItemsSource = targets.Select(path => ArchiveDirectory.RelativePath(this.workspace, path) ?? path).ToArray();
        DropTargetList.Visibility = Visibility.Visible;
        CloseEditorButton.Content = "跳过";
        TagInput.Visibility = Visibility.Collapsed;
        DropTagPicker.Visibility = Visibility.Visible;
        Loaded += LoadDropTagSuggestions;
        EnableBatchEntry();
    }

    internal string? SavedBatchSummary { get; private set; }

    private void EnableBatchEntry()
    {
        ChooseFileButton.Visibility = Visibility.Collapsed;
        TagInputRow.IsEnabled = SaveTagsButton.IsEnabled = true;
        UpdateEmptyState();
    }

    private async void LoadDropTagSuggestions(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadDropTagSuggestions;
        using var request = new CancellationTokenSource();
        loadingSuggestions = request;
        var cancellation = request.Token;
        try
        {
            var suggestions = await Task.Run(() => store.Search(workspace, "", cancellation).MatchingTags, cancellation);
            if (!cancellation.IsCancellationRequested)
            {
                string draft = DropTagPicker.Text;
                DropTagPicker.ItemsSource = suggestions;
                DropTagPicker.Text = draft;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!cancellation.IsCancellationRequested && TagStatus.Text.Length == 0)
                TagStatus.Text = "无法加载已有标签，可输入标签名称。";
        }
        finally
        {
            loadingSuggestions = null;
        }
    }

    internal void PreviewFileDetails(string filePath, DateTimeOffset? collectedAt)
    {
        Title = "Alana 文件详情";
        EditorHeading.Text = "文件详情";
        EditorDescription.Visibility = Visibility.Collapsed;
        ChooseFileButton.Visibility = Visibility.Collapsed;
        TargetLabel.Text = Path.GetFileName(filePath);
        CollectedAtText.Text = collectedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            ?? "暂无收纳记录";
        CollectionTimePanel.Visibility = Visibility.Visible;
        SelectFile(filePath);
        FileNameText.Text = filePath;
        if (currentFile is null)
        {
            EmptyTagsText.Visibility = Visibility.Collapsed;
            if (!File.Exists(filePath))
                TagStatus.Text = "文件已不可用，可能已被移动或删除。";
        }
    }

    private void ChooseFile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "选择要打标签的文件",
            InitialDirectory = currentFile is null ? workspace : Path.GetDirectoryName(currentFile),
            CheckFileExists = true,
            DereferenceLinks = false
        };
        if (picker.ShowDialog(this) == true && ConfirmPendingEdits())
            SelectFile(picker.FileName);
    }

    internal void SelectFile(string filePath)
    {
        try
        {
            string[] savedTags = store.ReadTags(workspace, filePath);
            currentFile = filePath;
            FileNameText.Text = ArchiveDirectory.RelativePath(workspace, filePath)!;
            tags.Clear();
            foreach (string tag in savedTags)
                tags.Add(tag);
            hasEdits = false;
            TagInput.Clear();
            TagStatus.Text = "";
            TagInputRow.IsEnabled = SaveTagsButton.IsEnabled = true;
            UpdateEmptyState();
            TagInput.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            TagStatus.Text = $"无法选择此文件。{ex.Message}";
        }
    }

    private void AddTag(object sender, RoutedEventArgs e) => AddTypedTag();

    private void AddTagWithEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is ComboBox { IsDropDownOpen: true })
            return;
        e.Handled = true;
        AddTypedTag();
    }

    private void AddTypedTag()
    {
        string tag = (dropTargets is null ? TagInput.Text : DropTagPicker.Text).Trim();
        if (tag.Length == 0)
            return;
        if (dropTargets is null)
            TagInput.Clear();
        else
        {
            DropTagPicker.SelectedIndex = -1;
            DropTagPicker.Text = "";
        }
        FocusTagInput();
        if (tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
        {
            TagStatus.Text = "这个标签已存在。";
            return;
        }
        tags.Add(tag);
        hasEdits = true;
        TagStatus.Text = "";
        UpdateEmptyState();
    }

    private void FocusTagInput()
    {
        if (dropTargets is null)
            TagInput.Focus();
        else
            DropTagPicker.Focus();
    }

    private void RemoveTag(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: string tag } || !tags.Remove(tag))
            return;
        hasEdits = true;
        TagStatus.Text = "";
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        EmptyTagsText.Text = "输入标签后按 Enter 或点击「添加标签」。";
        EmptyTagsText.Visibility = tags.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SaveTags(object sender, RoutedEventArgs e)
    {
        if (folder is null && dropTargets is null)
        {
            SaveCurrentTags();
            return;
        }

        AddTypedTag();
        if (tags.Count == 0)
        {
            TagStatus.Text = "请先输入要批量添加的标签。";
            return;
        }
        string[] additions = [.. tags];
        SetBatchSaving(true);
        TagStatus.Text = "正在为文件添加标签…";
        try
        {
            var result = await Task.Run(() => dropTargets is { } targets
                ? store.AddTags(workspace, targets, additions)
                : store.AddTagsToFolder(workspace, folder!, additions));
            TagStatus.Text = result == default
                ? "此文件夹没有直属文件。"
                : $"已更新 {result.Updated} 个文件，{result.Unchanged} 个已有这些标签，跳过 {result.Skipped} 个。";
            hasEdits = false;
            tags.Clear();
            UpdateEmptyState();
            if (dropTargets is not null)
                SavedBatchSummary = TagStatus.Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            TagStatus.Text = $"无法添加标签。{ex.Message}";
        }
        finally
        {
            SetBatchSaving(false);
            FocusTagInput();
        }
        if (SavedBatchSummary is not null)
            Close();
    }

    private void SetBatchSaving(bool saving)
    {
        savingBatch = saving;
        TagInputRow.IsEnabled = TagList.IsEnabled = SaveTagsButton.IsEnabled = CloseEditorButton.IsEnabled = !saving;
    }

    private bool SaveCurrentTags()
    {
        if (currentFile is null)
            return true;
        AddTypedTag();
        try
        {
            store.SaveTags(workspace, currentFile, tags);
            hasEdits = false;
            TagStatus.Text = "标签已保存。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            TagStatus.Text = $"无法保存标签。{ex.Message}";
            return false;
        }
    }

    private bool ConfirmPendingEdits()
    {
        if (!hasEdits && string.IsNullOrWhiteSpace(TagInput.Text))
            return true;
        if (folder is not null)
        {
            return MessageBox.Show(this, "要放弃尚未保存的批量标签吗？", "文件标签",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        }
        return MessageBox.Show(this, "要保存当前文件的标签修改吗？", "文件标签",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => SaveCurrentTags(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void CloseEditor(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = savingBatch || (dropTargets is null && !ConfirmPendingEdits());
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        loadingSuggestions?.Cancel();
        base.OnClosed(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (dropTargets is not null && e.Key == Key.Escape)
        {
            e.Handled = true;
            if (DropTagPicker.IsDropDownOpen)
                DropTagPicker.IsDropDownOpen = false;
            else
                Close();
        }
        base.OnPreviewKeyDown(e);
    }
}
