using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Alana;

public partial class HomeWindow
{
    private string? archiveRoot;
    private string? archivePath;
    private CancellationTokenSource? browseRequest;

    private bool BrowsingArchive => FileTabs.SelectedItem == ArchiveTab;
    private bool SearchingTags => FileTabs.SelectedItem == TagsTab;

    private void UpdateFileView()
    {
        string? root = workspace is null ? null : ArchiveDirectory.NormalizeRoot(workspace);
        if (!string.Equals(root, archiveRoot, StringComparison.OrdinalIgnoreCase))
            archivePath = archiveRoot = root;

        bool showBrowse = BrowsingArchive || SearchingTags;
        ArchiveAndTags.Visibility = showBrowse ? Visibility.Visible : Visibility.Collapsed;
        if (!showBrowse)
        {
            browseRequest?.Cancel();
            RefreshFiles(OpenDirectoryButton.IsEnabled);
            return;
        }
        RecentScroll.Visibility = EmptyRecent.Visibility = Visibility.Collapsed;
        ArchiveNavigation.Visibility = BrowsingArchive ? Visibility.Visible : Visibility.Collapsed;
        TagNavigation.Visibility = SearchingTags ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(BrowseList, BrowsingArchive ? "文件夹内容" : "带标签的文件");
        if (BrowsingArchive)
            UpdateBreadcrumbs();
        _ = LoadBrowseView();
    }

    private void UpdateBreadcrumbs()
    {
        ArchiveUpButton.IsEnabled = archivePath != archiveRoot;
        ArchiveRefreshButton.IsEnabled = archivePath is not null;
        if (archiveRoot is null || archivePath is null)
        {
            Breadcrumbs.ItemsSource = null;
            return;
        }
        var crumbs = new List<Breadcrumb> { new("工作目录", archiveRoot, "") };
        string relative = ArchiveDirectory.RelativePath(archiveRoot, archivePath)!;
        if (relative != ".")
        {
            string path = archiveRoot;
            foreach (string segment in relative.Split(Path.DirectorySeparatorChar))
            {
                path = Path.Combine(path, segment);
                crumbs.Add(new(segment, path, "›"));
            }
        }
        Breadcrumbs.ItemsSource = crumbs;
        _ = Dispatcher.InvokeAsync(BreadcrumbScroll.ScrollToRightEnd, DispatcherPriority.Loaded);
    }

    private void OpenBreadcrumb(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Breadcrumb crumb })
            BrowseTo(crumb.Path);
    }

    private void GoUp(object sender, RoutedEventArgs e)
    {
        if (archivePath != archiveRoot && Path.GetDirectoryName(archivePath) is { } parent)
            BrowseTo(parent);
    }

    private void RefreshArchive(object sender, RoutedEventArgs e) => _ = LoadBrowseView();

    private void BrowseTo(string path)
    {
        archivePath = path;
        NoticePanel.Visibility = Visibility.Collapsed;
        UpdateBreadcrumbs();
        _ = LoadBrowseView();
    }

    private void ChangeTagQuery(object sender, TextChangedEventArgs e)
    {
        if (TagQuery is not null && BrowseList is not null && SearchingTags)
            _ = LoadBrowseView(debounce: true);
    }

    private async Task LoadBrowseView(bool debounce = false)
    {
        browseRequest?.Cancel();
        if (archiveRoot is not { } root || archivePath is not { } path)
        {
            ClearBrowseResults();
            ShowBrowseStatus("请先在设置中选择工作目录。");
            return;
        }

        using var request = new CancellationTokenSource();
        browseRequest = request;
        var cancellation = request.Token;
        bool searching = SearchingTags;
        string query = TagQuery.Text;
        ClearBrowseResults();
        ShowBrowseStatus(searching ? "正在检索标签…" : "正在读取文件夹…");
        try
        {
            if (debounce)
                await Task.Delay(150, cancellation);

            var result = await Task.Run(() => searching
                ? SearchTags(root, query, cancellation)
                : ReadFolder(root, path, cancellation), cancellation);

            if (cancellation.IsCancellationRequested)
                return;
            BrowseList.ItemsSource = result.Rows;
            MatchingTags.ItemsSource = result.Tags;
            MatchingTagsPanel.Visibility = result.Tags.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowBrowseStatus(result.Rows.Length > 0 ? "" : result.EmptyMessage);
            FileCountText.Text = result.Rows.Length > 0
                ? searching ? $"{result.Rows.Length} 个文件" : $"{result.Rows.Length} 项"
                : "";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!cancellation.IsCancellationRequested)
                ShowBrowseStatus($"{(searching ? "无法检索标签" : "无法读取文件夹")}。{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(browseRequest, request))
                browseRequest = null;
        }
    }

    private BrowseResult SearchTags(string root, string query, CancellationToken cancellation)
    {
        var result = fileTags.Search(root, query, cancellation);
        var rows = result.Files.Select(file =>
        {
            string? folder = Path.GetDirectoryName(file.RelativePath);
            string location = string.IsNullOrEmpty(folder) ? "工作目录" : folder.Replace('\\', '/');
            return BrowseRow.FromFile(file.Path, $"{location}  ·  {string.Join("、", file.Tags)}");
        }).ToArray();
        string message = string.IsNullOrWhiteSpace(query)
            ? "当前工作目录还没有带标签的文件。可在「归档浏览」中右键添加标签。"
            : "没有匹配的标签。试试输入标签的一部分。";
        return new(rows, result.MatchingTags, message);
    }

    private static BrowseResult ReadFolder(string root, string path, CancellationToken cancellation)
    {
        var rows = ArchiveDirectory.Read(root, path, cancellation).Select(entry =>
        {
            string detail = entry.IsLink ? "链接" : "";
            var row = entry.IsDirectory ? new BrowseRow(entry.Path, entry.Name, detail, true, "", "")
                : BrowseRow.FromFile(entry.Path, detail);
            return row with { IsArchiveEntry = true, IsLink = entry.IsLink };
        }).ToArray();
        return new(rows, [], "此文件夹为空。");
    }

    private void ClearBrowseResults()
    {
        BrowseList.ItemsSource = null;
        MatchingTags.ItemsSource = null;
        MatchingTagsPanel.Visibility = Visibility.Collapsed;
        FileCountText.Text = "";
    }

    private void ShowBrowseStatus(string message)
    {
        BrowseStatus.Text = message;
        BrowseStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OpenBrowseEntry(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowseRow row } || archiveRoot is not { } root)
            return;
        if (row.IsLink)
        {
            ShowNotice("此项目是链接。请在资源管理器中查看链接目标。");
            return;
        }
        if (row.IsDirectory)
        {
            BrowseTo(row.Path);
            return;
        }
        var tab = FileTabs.SelectedItem;
        string? location = archivePath;
        try
        {
            await Task.Run(() => ArchiveDirectory.VerifyPath(root, row.Path, directory: false));
            if (archiveRoot == root && archivePath == location && FileTabs.SelectedItem == tab && IsVisible)
                OpenPath(row.Path, "无法打开文件");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (archiveRoot != root || archivePath != location || FileTabs.SelectedItem != tab || !IsVisible)
                return;
            ShowNotice($"无法打开文件。{ex.Message}");
            _ = LoadBrowseView();
        }
    }

    private void EditArchiveTags(object sender, RoutedEventArgs e)
    {
        if (!BrowsingArchive || archiveRoot is not { } root ||
            sender is not MenuItem { DataContext: BrowseRow { CanTag: true } row })
            return;

        ShowTagEditor(root, row.Path, row.IsDirectory);
    }

    private void ShowArchiveFileDetails(object sender, RoutedEventArgs e)
    {
        if (BrowsingArchive && archiveRoot is { } root &&
            sender is MenuItem { DataContext: BrowseRow { CanTag: true, IsDirectory: false } row })
            ShowFileDetails(root, row.Path);
    }

    protected override void OnClosed(EventArgs e)
    {
        browseRequest?.Cancel();
        base.OnClosed(e);
    }

    private sealed record Breadcrumb(string Name, string Path, string Separator);
    private sealed record BrowseResult(BrowseRow[] Rows, string[] Tags, string EmptyMessage);

    internal sealed record BrowseRow(string Path, string Name, string Detail, bool IsDirectory,
        string IconKind, string IconLabel)
    {
        public bool IsLink { get; init; }
        public bool IsArchiveEntry { get; init; }
        public bool CanTag => IsArchiveEntry && !IsLink;
        public string TagAction => IsDirectory ? "批量添加标签…" : "添加标签…";
        public string ActionName => $"{(IsDirectory ? "打开文件夹" : "打开文件")} {Name}";

        public static BrowseRow FromFile(string path, string detail)
        {
            string name = System.IO.Path.GetFileName(path);
            var (kind, label) = FileIcon(name);
            return new(path, name, detail, false, kind, label);
        }
    }
}
