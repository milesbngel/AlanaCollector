using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Alana;

public partial class HomeWindow : Window
{
    private readonly RecentFilesStore recentFiles;
    private readonly FavoriteFilesStore favoriteFiles;
    private readonly FileTagsStore fileTags;
    private readonly Action editSettings;
    private string? workspace;

    internal HomeWindow(RecentFilesStore recentFiles, FavoriteFilesStore favoriteFiles, FileTagsStore fileTags,
        string? workspace, Action editSettings)
    {
        this.recentFiles = recentFiles;
        this.favoriteFiles = favoriteFiles;
        this.fileTags = fileTags;
        this.editSettings = editSettings;
        InitializeComponent();
        HomeWhale.Source = WhaleAnimation.IdleFrame;
        Refresh(workspace);
    }

    internal void Refresh(string? workingDirectory)
    {
        if (!string.Equals(workspace, workingDirectory, StringComparison.OrdinalIgnoreCase))
            NoticePanel.Visibility = Visibility.Collapsed;
        workspace = workingDirectory;
        bool directoryAvailable = Directory.Exists(workspace);
        OpenDirectoryButton.IsEnabled = directoryAvailable;
        WorkingDirectoryText.Text = workspace ?? "尚未设置工作目录";
        UpdateFileView();
    }

    private void RefreshFiles(bool directoryAvailable)
    {
        IReadOnlyList<RecentFile> favorites = [];
        try
        {
            favorites = favoriteFiles.Files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowNotice("无法读取收藏记录。");
        }

        bool showingFavorites = FileTabs.SelectedItem == FavoritesTab;
        var starred = favorites.Select(file => file.TargetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = showingFavorites
            ? favorites
            : recentFiles.ForWorkspace(workspace).Where(file => File.Exists(file.TargetPath));
        var items = files.Select(file => FileRow.From(file, starred.Contains(file.TargetPath), canTag: !showingFavorites))
            .ToArray();
        RecentList.ItemsSource = items;
        AutomationProperties.SetName(RecentList, showingFavorites ? "收藏的文件" : "最近收纳的文件");
        FileCountText.Text = items.Length > 0 ? $"{items.Length} 个文件" : "";
        RecentScroll.Visibility = items.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyRecent.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = showingFavorites ? "还没有收藏的文件" : "还没有最近收纳的文件";
        EmptyHint.Text = showingFavorites
            ? "点「最近收纳」中文件旁的星标，收藏后就会显示在这里。"
            : directoryAvailable
                ? "把文件拖给鲸鱼，收纳完成后就能在这里打开。"
                : "在设置中选择一个可用的工作目录，再把文件拖给鲸鱼。";
    }

    private void ChangeFileTab(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != FileTabs || ArchiveAndTags is null)
            return;
        NoticePanel.Visibility = Visibility.Collapsed;
        UpdateFileView();
        RecentScroll.ScrollToTop();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Refresh(workspace);
    }

    private void EditSettings(object sender, RoutedEventArgs e) => editSettings();

    private void OpenWorkingDirectory(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(workspace))
        {
            OpenPath(workspace!, "无法打开工作目录");
            return;
        }
        Refresh(workspace);
        ShowNotice("工作目录已不可用，请在设置中重新选择。");
    }

    private void OpenRecentFile(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: FileRow row })
            return;
        if (!File.Exists(row.TargetPath))
        {
            Refresh(workspace);
            ShowNotice("找不到这个文件。它可能已被移动或删除。");
            return;
        }
        OpenPath(row.TargetPath, "无法打开文件");
    }

    private void EditRecentTags(object sender, RoutedEventArgs e)
    {
        if (FileTabs.SelectedItem != RecentTab || workspace is not { } root ||
            sender is not MenuItem { DataContext: FileRow { CanTag: true } row })
            return;

        ShowTagEditor(root, row.TargetPath, isDirectory: false);
    }

    private void ShowTagEditor(string root, string path, bool isDirectory)
    {
        var editor = new FileTagsWindow(root, fileTags, isDirectory ? path : null) { Owner = this };
        if (!isDirectory)
            editor.SelectFile(path);
        editor.ShowDialog();
    }

    private void ShowRecentFileDetails(object sender, RoutedEventArgs e)
    {
        if ((FileTabs.SelectedItem == RecentTab || FileTabs.SelectedItem == FavoritesTab) &&
            sender is MenuItem { DataContext: FileRow row })
        {
            var file = row.File;
            ShowFileDetails(file.Workspace, file.TargetPath, file.CollectedAt == default ? null : file.CollectedAt);
        }
    }

    private void ShowFileDetails(string root, string path, DateTimeOffset? savedTime = null)
    {
        root = ArchiveDirectory.NormalizeRoot(root);
        DateTimeOffset? collectedAt = recentFiles.FindCollectedAt(root, path) ?? savedTime;
        if (collectedAt is null)
        {
            try
            {
                collectedAt = favoriteFiles.Files.FirstOrDefault(file => file.CollectedAt != default &&
                    string.Equals(file.TargetPath, path, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(ArchiveDirectory.NormalizeRoot(file.Workspace), root, StringComparison.OrdinalIgnoreCase))?.CollectedAt;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // A missing timestamp does not prevent tag edits.
            }
        }
        var editor = new FileTagsWindow(root, fileTags) { Owner = this };
        editor.PreviewFileDetails(path, collectedAt);
        editor.ShowDialog();
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: FileRow row })
            return;

        try
        {
            row.IsFavorite = favoriteFiles.Toggle(row.File);
            NoticePanel.Visibility = Visibility.Collapsed;
            if (FileTabs.SelectedItem == FavoritesTab)
                RefreshFiles(OpenDirectoryButton.IsEnabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowNotice("无法更新收藏记录。");
        }
    }

    private void OpenPath(string path, string error)
    {
        try
        {
            using var opened = Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            NoticePanel.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowNotice($"{error}。{ex.Message}");
        }
    }

    private void ShowNotice(string message)
    {
        NoticeText.Text = message;
        NoticePanel.Visibility = Visibility.Visible;
    }

    internal sealed record FileRow(RecentFile File, string Name, string Folder, string Time, string IconKind, string IconLabel)
        : INotifyPropertyChanged
    {
        private bool isFavorite;

        public string TargetPath => File.TargetPath;
        public bool CanTag { get; init; }
        public string FavoriteAction => $"{(IsFavorite ? "取消收藏" : "收藏")} {Name}";
        public bool IsFavorite
        {
            get => isFavorite;
            set
            {
                if (isFavorite == value)
                    return;
                isFavorite = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteAction)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public static FileRow From(RecentFile file, bool isFavorite = false, bool canTag = false)
        {
            string name = Path.GetFileName(file.TargetPath);
            string folder = Path.GetDirectoryName(Path.GetRelativePath(file.Workspace, file.TargetPath))!;
            var collected = file.CollectedAt.LocalDateTime;
            string time = collected.Date == DateTime.Today
                ? $"今天 {collected.ToString("HH:mm", CultureInfo.InvariantCulture)}"
                : collected.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var (kind, label) = FileIcon(name);
            return new(file, name,
                string.IsNullOrEmpty(folder) ? "工作目录" : folder.Replace('\\', '/'), time, kind, label)
            {
                IsFavorite = isFavorite,
                CanTag = canTag
            };
        }
    }

    private static (string Kind, string Label) FileIcon(string name)
    {
        string extension = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        string kind = extension switch
        {
            "ppt" or "pptx" or "pptm" => "Slides",
            "doc" or "docx" or "docm" or "rtf" or "odt" => "Word",
            "xls" or "xlsx" or "xlsm" or "csv" or "ods" => "Sheet",
            "pdf" => "Pdf",
            "jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp" or "tif" or "tiff" or "heic" or "heif" or "avif" or "svg" => "Image",
            "mp4" or "mov" or "mkv" or "avi" or "wmv" or "webm" or "m4v" or "mpeg" or "mpg" or "flv" => "Video",
            _ => "File"
        };
        string label = extension.Length is > 0 and <= 4 && extension.All(char.IsAsciiLetterOrDigit)
            ? extension.ToUpperInvariant()
            : "FILE";
        return (kind, label);
    }
}
