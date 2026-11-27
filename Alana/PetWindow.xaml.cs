using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Alana;

public partial class PetWindow : Window
{
    private readonly SettingsStore store;
    private readonly WhaleAnimation animation;
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private PetSettings settings;
    private string? loadWarning;
    private nint handle;
    private HwndSource? source;
    private Point? pointerStart;
    private Point pointerOffset;
    private bool dragging;
    private bool movingFiles;
    private bool quitAfterMove;
    private bool settingsOpen;
    private IReadOnlyList<FileMoveResult> lastResults = [];

    internal PetWindow(SettingsStore store, PetSettings settings, string? warning)
    {
        this.store = store;
        this.settings = settings;
        loadWarning = warning;
        InitializeComponent();
        animation = new WhaleAnimation(Whale);
        ApplyTopmost();
        statusTimer.Tick += (_, _) => CloseStatus();
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            source = HwndSource.FromHwnd(handle);
            source?.AddHook(HandleWindowMessage);
        };
        Loaded += (_, _) =>
        {
            DesktopPlacement.Place(handle, settings.Position);
            if (!Directory.Exists(settings.WorkingDirectory))
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    if (IsVisible)
                        ShowSettings();
                }));
            }
        };
    }

    private nint HandleWindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int DisplayChange = 0x007E;
        const int SettingChange = 0x001A;
        if (message is DisplayChange or SettingChange)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (!dragging && IsVisible)
                    DesktopPlacement.KeepVisible(handle, snap: false);
            }));
        }
        return 0;
    }

    private void BeginPetDrag(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            Dispatcher.BeginInvoke(new Action(OpenWorkingDirectory));
            return;
        }

        Point offset = e.GetPosition(PetSurface);
        Point screenPoint = PetSurface.PointToScreen(offset);
        if (!Mouse.Capture(PetSurface))
            return;
        pointerOffset = offset;
        pointerStart = screenPoint;
    }

    private void MovePet(object sender, MouseEventArgs e)
    {
        if (pointerStart is null)
            return;
        MovePetTo(PetSurface.PointToScreen(e.GetPosition(PetSurface)));
        e.Handled = dragging;
    }

    private void MovePetTo(Point pointer)
    {
        double scale = DesktopPlacement.Scale(handle);
        if (!dragging && pointerStart is { } start)
        {
            if (Math.Abs(pointer.X - start.X) < SystemParameters.MinimumHorizontalDragDistance * scale &&
                Math.Abs(pointer.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance * scale)
                return;
            dragging = true;
            CloseStatus();
        }
        DesktopPlacement.Move(handle, (int)Math.Round(pointer.X - pointerOffset.X * scale),
            (int)Math.Round(pointer.Y - pointerOffset.Y * scale));
    }

    private void EndPetDrag(object sender, MouseButtonEventArgs e)
    {
        if (pointerStart is not null)
            MovePetTo(PetSurface.PointToScreen(e.GetPosition(PetSurface)));
        FinishPetDrag();
    }

    private void LostPetDrag(object sender, MouseEventArgs e) => FinishPetDrag();

    private void FinishPetDrag()
    {
        bool moved = dragging;
        dragging = false;
        pointerStart = null;
        if (Mouse.Captured == PetSurface)
            Mouse.Capture(null);
        if (!moved)
            return;
        DesktopPlacement.KeepVisible(handle, snap: true);
        SaveDesktopState();
    }

    private bool CanAcceptFiles(DragEventArgs e) =>
        !movingFiles && !settingsOpen && settings.WorkingDirectory is not null &&
        (e.AllowedEffects & DragDropEffects.Move) != 0 &&
        e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false);

    private void UpdateFileHover(object sender, DragEventArgs e)
    {
        e.Handled = true;
        bool accepts = CanAcceptFiles(e);
        e.Effects = accepts ? DragDropEffects.Move : DragDropEffects.None;
        animation.Hover(accepts);
        if (settings.WorkingDirectory is null && e.RoutedEvent == PreviewDragEnterEvent &&
            e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
            ShowStatus("双击鲸鱼，先设置工作目录。");
    }

    private void LeaveFileHover(object sender, DragEventArgs e)
    {
        e.Handled = true;
        animation.Hover(false);
    }

    private async void DropFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        // An optimized move must not instruct Explorer to delete the sources.
        e.Effects = DragDropEffects.None;
        animation.Hover(false);
        if (!CanAcceptFiles(e))
            return;

        string[] paths;
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop, autoConvert: false) is not string[] { Length: > 0 } files)
                return;
            paths = files;
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException)
        {
            ShowStatus("无法读取拖入的文件路径。");
            return;
        }

        ShellDrop.ReportNoSourceDeletion(e.Data);
        var dropSettings = settings;
        var receivedOn = DateOnly.FromDateTime(DateTime.Today);
        movingFiles = true;
        animation.Swallow();
        ShowStatus($"正在归类 {paths.Length} 项…", dismiss: false);
        try
        {
            // Let OLE finish the drop and the source release any handles before the move starts.
            await Dispatcher.Yield(DispatcherPriority.Background);
            lastResults = await FileSorter.MoveAsync(paths, dropSettings, receivedOn, handle);
            ResultsMenu.IsEnabled = true;
            string notice = ResultsWindow.Summarize(lastResults);
            if (!Directory.Exists(dropSettings.WorkingDirectory))
                notice += "\n工作目录不可用，双击鲸鱼重新选择。";
            else if (lastResults.Any(result => result.Outcome != MoveOutcome.Moved))
                notice += "\n右键查看详情。";
            ShowStatus(notice);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            ShowStatus($"无法完成文件移动。{ex.Message}");
        }
        finally
        {
            movingFiles = false;
            if (quitAfterMove)
                Close();
        }
    }

    private void OpenWorkingDirectory()
    {
        if (!Directory.Exists(settings.WorkingDirectory))
        {
            ShowSettings();
            return;
        }
        try
        {
            using var explorer = Process.Start(new ProcessStartInfo
            {
                FileName = settings.WorkingDirectory,
                UseShellExecute = true
            });
        }
        catch (Win32Exception ex)
        {
            ShowStatus($"无法打开工作目录。{ex.Message}");
        }
    }

    private void ShowSettings(object sender, RoutedEventArgs e) => ShowSettings();

    private void ShowSettings()
    {
        if (settingsOpen)
            return;
        settingsOpen = true;
        CloseStatus();
        try
        {
            string? warning = loadWarning;
            if (warning is null && settings.WorkingDirectory is not null && !Directory.Exists(settings.WorkingDirectory))
                warning = "工作目录不可用，请重新选择文件夹。";
            var window = new SettingsWindow(
                settings with { Position = DesktopPlacement.GetPosition(handle) }, store.Save, warning)
            {
                Owner = this
            };
            if (window.ShowDialog() == true && window.UpdatedSettings is { } updated)
            {
                settings = updated;
                loadWarning = null;
            }
        }
        finally
        {
            settingsOpen = false;
        }
    }

    private void ToggleTopmost(object sender, RoutedEventArgs e)
    {
        settings = settings with { AlwaysOnTop = TopmostMenu.IsChecked };
        ApplyTopmost();
        SaveDesktopState();
    }

    private void ApplyTopmost()
    {
        Topmost = settings.AlwaysOnTop;
        TopmostMenu.IsChecked = Topmost;
    }

    private void ShowResults(object sender, RoutedEventArgs e)
    {
        CloseStatus();
        new ResultsWindow(lastResults) { Owner = this }.ShowDialog();
    }

    private void ExitPet(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (movingFiles)
        {
            e.Cancel = true;
            quitAfterMove = true;
            ShowStatus("当前批次完成后退出。", dismiss: false);
        }
        else
        {
            SaveDesktopState();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        animation.Stop();
        CloseStatus();
        source?.RemoveHook(HandleWindowMessage);
        base.OnClosed(e);
    }

    private void SaveDesktopState()
    {
        settings = settings with { Position = DesktopPlacement.GetPosition(handle) ?? settings.Position };
        if (loadWarning is not null)
            return;
        try
        {
            store.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存桌宠状态。{ex.Message}");
        }
    }

    private void ShowStatus(string text, bool dismiss = true)
    {
        statusTimer.Stop();
        StatusText.Text = text;
        StatusPopup.IsOpen = true;
        if (dismiss)
            statusTimer.Start();
    }

    private void CloseStatus()
    {
        statusTimer.Stop();
        StatusPopup.IsOpen = false;
    }
}
