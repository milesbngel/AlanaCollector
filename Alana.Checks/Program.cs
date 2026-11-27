using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Alana;

internal static class Program
{
    private static readonly DateOnly ArchiveDay = new(2026, 1, 1);
    private const string ArchiveFolder = "20260101";

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var testDirectory = Directory.CreateDirectory(Path.Combine(".artifacts", $"check-{Guid.NewGuid():N}"));
        try
        {
            CheckRulesAndSettings(testDirectory.FullName);
            CheckFileMoves(testDirectory.FullName);
            CheckDatedFileMoves(testDirectory.FullName);
            CheckCrossVolumeMove(testDirectory.FullName);
            CheckWindowAndAnimation(testDirectory.FullName);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            testDirectory.Delete(recursive: true);
        }
    }

    private static void CheckRulesAndSettings(string directory)
    {
        var groups = GroupRules.Normalize(PetSettings.Defaults().Groups.Append(
            new FormatGroup("压缩", ["zip", " 7Z ", ".TAR"])));
        var rules = new GroupRules(groups);
        Require(groups.All(group => group.ArchiveByDate), "Default and custom groups must use dated archives.");
        Require(rules.GetGroup("工作.XLSX") is { Name: "Office", ArchiveByDate: true },
            "Office matching is case-insensitive and defaults to dated archives.");
        Require(rules.GetGroup("bundle.source.TAR").Name == "压缩", "The last extension controls the group.");
        Require(rules.GetGroup(".zip") is { Name: "其他", ArchiveByDate: true } &&
            rules.GetGroup("LICENSE") is { Name: "其他", ArchiveByDate: true },
            "Extensionless names should use the dated fallback.");
        ExpectInvalid(() => GroupRules.Normalize(groups.Append(new("备份", ["ZIP"]))));
        ExpectInvalid(() => GroupRules.Normalize([new("..", ["png"])]));
        ExpectInvalid(() => GroupRules.Normalize([new(@"外部\目录", ["png"])]));
        ExpectInvalid(() => GroupRules.Normalize([new("CON.txt", ["txt"])]));
        ExpectInvalid(() => GroupRules.Normalize([new("其他", ["txt"])]));
        ExpectInvalid(() => GroupRules.Normalize([new("压缩", [".tar.gz"])]));

        string config = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(config);
        File.WriteAllText(config, """
            {"groups":[{"name":"Office","extensions":[".ppt"],"archiveByDate":false},
                       {"name":"图片","extensions":[".png"]}],"alwaysOnTop":false}
            """);
        var legacy = store.Load(out var legacyWarning);
        Require(legacyWarning is null && legacy.Groups.All(group => group.ArchiveByDate) &&
            legacy.Groups[0].Extensions.SequenceEqual([".ppt"]), "Old settings should opt in once and keep their formats.");
        var editedGroups = groups.Select(group => group.Name == "图片" ? group with { ArchiveByDate = false } : group).ToArray();
        var settings = new PetSettings(directory, editedGroups, false, new(-250, 42));
        store.Save(settings);
        var restored = store.Load(out string? warning);
        Require(warning is null && restored.Position == settings.Position && !restored.AlwaysOnTop &&
            restored.WorkingDirectory == directory &&
            !restored.Groups.Single(group => group.Name == "图片").ArchiveByDate &&
            new GroupRules(restored.Groups).GetGroup("test.zip") is { Name: "压缩", ArchiveByDate: true },
            "Workspace, rules, topmost and position must survive a save/load round trip.");
        Console.WriteLine("PASS classification, rule validation and settings persistence");
    }

    private static void CheckFileMoves(string directory)
    {
        var incoming = Directory.CreateDirectory(Path.Combine(directory, "incoming"));
        var work = Directory.CreateDirectory(Path.Combine(directory, "工作目录"));
        var office = work.CreateSubdirectory("Office");
        string existing = Write(office.FullName, "计划.XLSX", "existing");
        string document = Write(incoming.FullName, "计划.XLSX", "document");
        string photo = Write(incoming.FullName, "海洋.PNG", "photo");
        string video = Write(incoming.FullName, "clip.mp4", "video");
        string custom = Write(incoming.FullName, "bundle.zip", "zip");
        string unknown = Write(incoming.FullName, "unknown.dat", "unknown");
        string noExtension = Write(incoming.FullName, "LICENSE", "license");
        string locked = Write(incoming.FullName, "busy.docx", "locked");
        string folder = incoming.CreateSubdirectory("folder.jpg").FullName;
        var settings = PetSettings.Defaults() with
        {
            WorkingDirectory = work.FullName,
            Groups = GroupRules.Normalize(PetSettings.Defaults().Groups
                .Select(group => group with { ArchiveByDate = false })
                .Append(new("压缩", ["zip"], ArchiveByDate: false)))
        };

        using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var batch = Move([document, photo, locked, video, custom, unknown, noExtension, folder, existing, document], settings);
            VerifyMoved(batch[0], office.FullName, "document");
            Require(!string.Equals(batch[0].Destination, existing, StringComparison.OrdinalIgnoreCase) &&
                File.ReadAllText(existing) == "existing" &&
                string.Equals(Path.GetExtension(batch[0].Destination), ".xlsx", StringComparison.OrdinalIgnoreCase),
                "A name collision must preserve the existing file and the incoming extension.");
            VerifyMoved(batch[1], Path.Combine(work.FullName, "图片"), "photo");
            Require(batch[2].Outcome == MoveOutcome.Failed && File.Exists(locked), "Locked source must remain in place.");
            VerifyMoved(batch[3], Path.Combine(work.FullName, "视频"), "video");
            VerifyMoved(batch[4], Path.Combine(work.FullName, "压缩"), "zip");
            VerifyMoved(batch[5], Path.Combine(work.FullName, "其他", ArchiveFolder), "unknown");
            VerifyMoved(batch[6], Path.Combine(work.FullName, "其他", ArchiveFolder), "license");
            Require(batch.Skip(7).All(result => result.Outcome == MoveOutcome.Skipped) && Directory.Exists(folder),
                "Folder, already-sorted file and repeat path must be skipped.");

            var repeat = Move([batch[0].Destination!], settings);
            Require(repeat.Single().Outcome == MoveOutcome.Skipped && File.Exists(batch[0].Destination),
                "A file fed after it has been sorted must remain in place.");
        }

        var blocked = work.CreateSubdirectory("受限");
        string protectedFile = Write(incoming.FullName, "example.blocked", "keep");
        var currentUser = WindowsIdentity.GetCurrent().User!;
        var accessBefore = blocked.GetAccessControl();
        var accessDuring = blocked.GetAccessControl();
        accessDuring.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.CreateFiles, AccessControlType.Deny));
        blocked.SetAccessControl(accessDuring);
        try
        {
            var configured = settings with
            {
                Groups = GroupRules.Normalize(settings.Groups.Append(new("受限", ["blocked"], ArchiveByDate: false)))
            };
            var result = Move([protectedFile], configured).Single();
            Require(result.Outcome == MoveOutcome.Failed && File.ReadAllText(protectedFile) == "keep" &&
                !File.Exists(Path.Combine(blocked.FullName, "example.blocked")),
                "Denied destination must leave the source unchanged.");
        }
        finally
        {
            blocked.SetAccessControl(accessBefore);
        }

        string absent = Path.Combine(directory, "disconnected");
        var unavailable = Move([protectedFile], settings with { WorkingDirectory = absent }).Single();
        Require(unavailable.Outcome == MoveOutcome.Failed && !Directory.Exists(absent) &&
            File.ReadAllText(protectedFile) == "keep", "Unavailable workspace must leave the source unchanged.");
        Console.WriteLine("PASS real Shell moves, collision, mixed batch, retry, locked file and unwritable destination");
    }

    private static void CheckDatedFileMoves(string directory)
    {
        var incoming = Directory.CreateDirectory(Path.Combine(directory, "dated-incoming"));
        var work = Directory.CreateDirectory(Path.Combine(directory, "dated-work"));
        var office = work.CreateSubdirectory("Office");
        string undated = Write(office.FullName, "旧文件.ppt", "flat");
        string presentation = Write(incoming.FullName, "test.ppt", "first");
        File.SetLastWriteTime(presentation, new DateTime(2025, 2, 3));
        var settings = PetSettings.Defaults() with { WorkingDirectory = work.FullName };

        string datedOffice = Path.Combine(office.FullName, ArchiveFolder);
        var results = Move([presentation, undated], settings);
        VerifyMoved(results[0], datedOffice, "first");
        VerifyMoved(results[1], datedOffice, "flat");
        string archived = Path.Combine(datedOffice, "test.ppt");
        Require(results[0].Destination == archived, "The exact relative destination should be Office/20260101/test.ppt.");

        string collision = Write(incoming.FullName, "test.ppt", "second");
        var renamed = Move([collision], settings).Single();
        VerifyMoved(renamed, datedOffice, "second");
        Require(renamed.Destination != archived && File.ReadAllText(archived) == "first",
            "A collision in a dated subfolder must preserve the archived file.");

        var nextDay = ArchiveDay.AddDays(1);
        var repeated = Move([archived], settings, nextDay).Single();
        Require(repeated.Outcome == MoveOutcome.Skipped && File.ReadAllText(archived) == "first" &&
            !Directory.Exists(Path.Combine(office.FullName, "20260102")),
            "Refeeding a previously dated file must keep its archive date.");

        string blockedDate = Write(office.FullName, "20260102", "already a file");
        string nextPresentation = Write(incoming.FullName, "second.ppt", "keep");
        var blocked = Move([nextPresentation], settings, nextDay).Single();
        Require(blocked.Outcome == MoveOutcome.Failed && File.ReadAllText(nextPresentation) == "keep" &&
            File.ReadAllText(blockedDate) == "already a file", "A blocked date path must leave both files in place.");
        Console.WriteLine("PASS dated directory routing, naming collision, repeat drop and blocked date directory");
    }

    private static void CheckCrossVolumeMove(string directory)
    {
        string temp = Path.GetTempPath();
        if (string.Equals(Path.GetPathRoot(directory), Path.GetPathRoot(temp), StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("SKIP cross-volume move (workspace and temp directory are on the same drive)");
            return;
        }

        var external = Directory.CreateDirectory(Path.Combine(temp, $"AlanaCheck-{Guid.NewGuid():N}"));
        try
        {
            var work = Directory.CreateDirectory(Path.Combine(directory, "cross-volume"));
            string path = Write(external.FullName, "跨盘.docx", "cross-volume data");
            var settings = PetSettings.Defaults() with { WorkingDirectory = work.FullName };
            VerifyMoved(Move([path], settings).Single(), Path.Combine(work.FullName, "Office", ArchiveFolder),
                "cross-volume data");
            Console.WriteLine("PASS cross-volume move");
        }
        finally
        {
            external.Delete(recursive: true);
        }
    }

    private static void CheckWindowAndAnimation(string directory)
    {
        var app = new Application
        {
            Resources = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Alana;component/Theme.xaml")
            },
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        var store = new SettingsStore(Path.Combine(directory, "window.json"));
        var settings = PetSettings.Defaults() with { WorkingDirectory = directory };
        var window = new PetWindow(store, settings, null);
        window.Show();
        Pump(150);
        Require(window.AllowsTransparency && window.WindowStyle == WindowStyle.None && window.Topmost,
            "The live desktop window should be transparent, frameless and initially topmost.");

        nint handle = new WindowInteropHelper(window).Handle;
        Require(handle != 0, "The desktop window should have a native handle.");
        Require(DesktopPlacement.FitAxis(-1910, 166, -1920, 0, 16) == -1920 &&
            DesktopPlacement.FitAxis(-176, 166, -1920, 0, 16) == -166 &&
            DesktopPlacement.FitAxis(19, 166, 0, 1920, 16) == 19 &&
            DesktopPlacement.FitAxis(-100, 166, 0, 1920, 0) == 0,
            "Snapping must handle near/far edges, negative coordinates and off-screen positions.");
        var work = SystemParameters.WorkArea;
        double scale = DesktopPlacement.Scale(handle);
        int left = (int)Math.Round(work.Left * scale);
        int top = (int)Math.Round(work.Top * scale);
        int right = (int)Math.Round(work.Right * scale) - (int)Math.Round(window.ActualWidth * scale);
        int bottom = (int)Math.Round(work.Bottom * scale) - (int)Math.Round(window.ActualHeight * scale);
        foreach (var corner in new[] { (left, top), (right, top), (right, bottom), (left, bottom) })
        {
            DesktopPlacement.Move(handle,
                corner.Item1 + (corner.Item1 == left ? 5 : -5),
                corner.Item2 + (corner.Item2 == top ? 5 : -5));
            DesktopPlacement.KeepVisible(handle, snap: true);
            var actual = DesktopPlacement.GetPosition(handle)!;
            Require(Math.Abs(actual.X - corner.Item1) <= 1 && Math.Abs(actual.Y - corner.Item2) <= 1,
                $"The native WPF window should snap to the work area corner {corner}, got {actual}.");
        }
        var saved = DesktopPlacement.GetPosition(handle)!;
        window.Close();
        var restored = store.Load(out _);
        Require(restored.Position == saved, "The actual native position should persist on close.");
        var restoredWindow = new PetWindow(store, restored, null);
        restoredWindow.Show();
        Pump(100);
        Require(DesktopPlacement.GetPosition(new WindowInteropHelper(restoredWindow).Handle) == saved,
            "A new window should restore the previous native position.");
        var topmostMenu = (MenuItem)restoredWindow.FindName("TopmostMenu");
        topmostMenu.IsChecked = false;
        topmostMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(!restoredWindow.Topmost && !store.Load(out _).AlwaysOnTop,
            "The topmost menu must update and persist the live window's topmost setting.");
        CheckDropEvents(restoredWindow, directory);
        restoredWindow.Close();

        CheckSettingsEditor(settings, store);

        var image = new Image();
        var animation = new WhaleAnimation(image);
        Require(Frame(image) == 0, "The idle whale must be closed.");
        animation.Hover(true);
        Pump(500);
        Require(Frame(image) == 7, "Hovering must hold the mouth fully open.");
        animation.Hover(false);
        Pump(500);
        Require(Frame(image) == 0, "Leaving the drop target must close the mouth.");
        animation.Hover(true);
        Pump(500);
        animation.Swallow();
        Pump(170);
        Require(Frame(image) > 7, "Swallowing must play the second half of the sprite sheet.");
        Pump(500);
        Require(Frame(image) == 0, "The animation must return to idle after swallowing.");
        animation.Stop();
        app.Shutdown();
        Console.WriteLine("PASS live WPF window, snap to all corners, position restoration, settings window and animation");
    }

    private static void CheckSettingsEditor(PetSettings settings, SettingsStore store)
    {
        var dialog = new SettingsWindow(settings, store.Save, null);
        dialog.Loaded += (_, _) =>
        {
            CheckHelpWindow(dialog);
            var list = (ListBox)dialog.FindName("GroupList");
            var archive = (CheckBox)dialog.FindName("DailyArchiveCheck");
            var formats = (ItemsControl)dialog.FindName("ExtensionList");
            var picker = (ComboBox)dialog.FindName("ExtensionPicker");
            var add = (Button)dialog.FindName("AddExtensionButton");
            Require(list.SelectedIndex == 0 && archive.IsChecked == true, "Office should open with the dated archive switch on.");
            archive.IsChecked = false;
            var ppt = (ContentPresenter)formats.ItemContainerGenerator.ContainerFromItem(".ppt");
            var removePpt = (Button)System.Windows.Media.VisualTreeHelper.GetChild(ppt, 0);
            removePpt.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!formats.Items.Contains(".ppt") && dialog.AvailableExtensions.Contains(".ppt"),
                "Removing a chip should make its format available again.");
            picker.Text = ".unsaved";
            list.SelectedIndex = 1;
            Require(archive.IsChecked == true && picker.Text == "", "Selecting a different group must load its own settings.");
            picker.SelectedItem = ".ppt";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            picker.Text = "PNG";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(formats.Items.Cast<string>().Count(extension => extension == ".png") == 1 &&
                formats.Items.Contains(".ppt") && !dialog.AvailableExtensions.Contains(".ppt"),
                "A dropdown selection can be reassigned and duplicates must be rejected.");

            ((Button)dialog.FindName("AddGroupButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(list.SelectedIndex == 3 && archive.IsChecked == true, "A new group should open with dated archives on.");
            ((TextBox)dialog.FindName("GroupNameInput")).Text = "项目";
            picker.Text = "  ProjectData  ";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)dialog.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Require(dialog.ShowDialog() == true, "The settings dialog should save edited groups.");
        var saved = store.Load(out _).Groups;
        Require(saved is [{ ArchiveByDate: false }, { ArchiveByDate: true }, { ArchiveByDate: true },
                    { Name: "项目", ArchiveByDate: true }] &&
                !saved[0].Extensions.Contains(".ppt") && saved[1].Extensions.Contains(".ppt") &&
                saved[3].Extensions.SequenceEqual([".projectdata"]),
            "The dialog must persist date options and extension additions and removals.");
        Console.WriteLine("PASS settings group navigation, format chips and editing, and dated archive switches");
    }

    private static void CheckHelpWindow(SettingsWindow settings)
    {
        var button = (Button)settings.FindName("HelpButton");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var help = settings.OwnedWindows.OfType<HelpWindow>().Single();
        var topics = (ListBox)help.FindName("HelpTopics");
        var reader = (FlowDocumentScrollViewer)help.FindName("HelpReader");
        Require(help.IsVisible && topics.SelectedIndex == 0 && reader.IsSelectionEnabled,
            "The settings help button must open the first chapter with selectable text.");

        string[] chapterText = ["保存设置", "原分组", "Office/20260101/test.ppt", "置顶", "上次移动结果"];
        Require(topics.Items.Count == chapterText.Length, "The help table of contents should expose every chapter.");
        for (int index = 0; index < chapterText.Length; index++)
        {
            topics.SelectedIndex = index;
            var document = reader.Document;
            string content = new TextRange(document.ContentStart, document.ContentEnd).Text;
            Require(content.Contains(chapterText[index], StringComparison.Ordinal), "Each chapter must display its own article.");
        }

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(settings.OwnedWindows.OfType<HelpWindow>().Single() == help, "Reopening help should activate the same window.");
        ((Button)help.FindName("CloseHelpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!help.IsVisible && settings.IsVisible, "Closing help should return to settings.");
        Console.WriteLine("PASS settings help entry, chapter navigation, and return to settings");
    }

    private static void CheckDropEvents(PetWindow window, string directory)
    {
        string sample = Write(directory, "drop.xlsx", "WPF drop");
        var data = new DataObject(DataFormats.FileDrop, new[] { sample });
        var whale = (Image)window.FindName("Whale");
        var enter = RaiseDropEvent(window, DragDrop.PreviewDragEnterEvent, data);
        Pump(500);
        Require(enter.Effects == DragDropEffects.Move && Frame(whale) == 7 && File.Exists(sample),
            "The real window must open on file hover and wait to move the source.");
        RaiseDropEvent(window, DragDrop.PreviewDragLeaveEvent, data);
        Pump(500);
        Require(Frame(whale) == 0 && File.Exists(sample), "Canceling the drag must keep the source and close the mouth.");

        RaiseDropEvent(window, DragDrop.PreviewDragEnterEvent, data);
        string today = DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string destination = Path.Combine(directory, "Office", today, "drop.xlsx");
        var drop = RaiseDropEvent(window, DragDrop.PreviewDropEvent, data);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!File.Exists(destination) && DateTime.UtcNow < deadline)
            Pump(50);

        Require(drop.Effects == DragDropEffects.None && !File.Exists(sample) &&
            File.Exists(destination) && File.ReadAllText(destination) == "WPF drop",
            "The WPF drop handler must move the file without asking the source to delete it.");
        Pump(1300);
        Require(Frame(whale) == 0, "The swallow animation must finish after the file is moved.");
        Console.WriteLine("PASS WPF routed hover, cancel and drop through to real Shell move");
    }

    private static DragEventArgs RaiseDropEvent(PetWindow window, RoutedEvent routedEvent, IDataObject data)
    {
        // WPF constructs these arguments internally for OLE. Route the same data through the actual window handlers.
        var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var arguments = (DragEventArgs)constructor.Invoke(
            [data, (int)DragDropKeyStates.LeftMouseButton, (int)DragDropEffects.Move, window, new Point(25, 25)]);
        arguments.RoutedEvent = routedEvent;
        window.RaiseEvent(arguments);
        return arguments;
    }

    private static int Frame(Image image)
    {
        var frame = (CroppedBitmap)image.Source;
        return frame.SourceRect.X / frame.PixelWidth + frame.SourceRect.Y / frame.PixelHeight * 4;
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static IReadOnlyList<FileMoveResult> Move(string[] paths, PetSettings settings, DateOnly? receivedOn = null) =>
        FileSorter.MoveAsync(paths, settings, receivedOn ?? ArchiveDay, owner: 0)
            .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private static string Write(string directory, string name, string content)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static void VerifyMoved(FileMoveResult result, string directory, string content)
    {
        Require(result.Outcome == MoveOutcome.Moved && result.Destination is not null &&
            string.Equals(Path.GetDirectoryName(result.Destination), directory, StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(result.Source) && File.ReadAllText(result.Destination) == content,
            $"Expected a successful move to {directory}, got {result}");
    }

    private static void ExpectInvalid(Action validate)
    {
        try { validate(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("An invalid rule was accepted.");
    }

    private static void Require(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException(message);
    }

}
