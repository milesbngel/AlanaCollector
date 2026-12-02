using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
            CheckRecentFiles(testDirectory.FullName);
            CheckArchiveAndTags(testDirectory.FullName);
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
        Require(groups.All(group => group.ArchiveMode == ArchiveMode.Daily), "Default and custom groups must use dated archives.");
        Require(rules.GetGroup("工作.XLSX") is { Name: "Office", ArchiveMode: ArchiveMode.Daily },
            "Office matching is case-insensitive and defaults to dated archives.");
        Require(rules.GetGroup("bundle.source.TAR").Name == "压缩", "The last extension controls the group.");
        Require(rules.GetGroup(".zip") is { Name: "其他", ArchiveMode: ArchiveMode.Daily } &&
            rules.GetGroup("LICENSE") is { Name: "其他", ArchiveMode: ArchiveMode.Daily },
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
            {"groups":[{"name":"Office","extensions":[".ppt"]},
                       {"name":"图片","extensions":[".png"]}],"alwaysOnTop":false}
            """);
        var legacy = store.Load(out var legacyWarning);
        Require(legacyWarning is null && legacy.Groups.All(group => group.ArchiveMode == ArchiveMode.Daily) &&
            legacy.Groups[0].Extensions.SequenceEqual([".ppt"]), "Old settings should opt in once and keep their formats.");
        File.WriteAllText(config, """
            {"version":1,"groups":[{"name":"Office","extensions":[".ppt"],"archiveByDate":false},
                                  {"name":"图片","extensions":[".png"],"archiveByDate":true}],"alwaysOnTop":false}
            """);
        var fromVersionOne = store.Load(out var versionWarning);
        Require(versionWarning is null && fromVersionOne is { Version: 2, OtherArchiveMode: ArchiveMode.Daily, PromptForTagsAfterDrop: false } &&
            fromVersionOne.Groups is [{ ArchiveMode: ArchiveMode.None }, { ArchiveMode: ArchiveMode.Daily }],
            "Version one must retain explicit flat and daily choices and default to no tag prompt.");
        var editedGroups = groups.Select(group => group.Name == "图片" ? group with { ArchiveMode = ArchiveMode.Monthly } : group).ToArray();
        var settings = new PetSettings(directory, editedGroups, false, new(-250, 42))
        {
            OtherArchiveMode = ArchiveMode.None,
            PromptForTagsAfterDrop = true
        };
        store.Save(settings);
        var restored = store.Load(out string? warning);
        Require(warning is null && restored.Position == settings.Position && !restored.AlwaysOnTop &&
            restored.WorkingDirectory == directory &&
            restored.Groups.Single(group => group.Name == "图片").ArchiveMode == ArchiveMode.Monthly &&
            restored.OtherArchiveMode == ArchiveMode.None && restored.PromptForTagsAfterDrop &&
            new GroupRules(restored.Groups).GetGroup("test.zip") is { Name: "压缩", ArchiveMode: ArchiveMode.Daily } &&
            !File.ReadAllText(config).Contains("archiveByDate"),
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
                .Select(group => group with { ArchiveMode = ArchiveMode.None })
                .Append(new("压缩", ["zip"], ArchiveMode.None)))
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
                Groups = GroupRules.Normalize(settings.Groups.Append(new("受限", ["blocked"], ArchiveMode.None)))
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

    private static void CheckArchiveAndTags(string directory)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(directory, "browse-check"));
        var office = workspace.CreateSubdirectory("Office");
        var date = office.CreateSubdirectory(ArchiveFolder);
        var nested = date.CreateSubdirectory("客户");
        var other = Directory.CreateDirectory(Path.Combine(directory, "browse-check-extra"));
        Write(workspace.FullName, "aaa.txt", "root");
        string budget = Write(date.FullName, "预算.xlsx", "budget");
        string slides = Write(nested.FullName, "方案.ppt", "incoming slides");
        string existing = Write(date.FullName, "方案.ppt", "existing slides");
        string isolated = Write(other.FullName, "独立.txt", "other workspace");
        Require(ArchiveDirectory.Read(workspace.FullName, workspace.FullName, default).Select(entry => entry.Name)
                .SequenceEqual(["Office", "aaa.txt"]) &&
            ArchiveDirectory.Read(workspace.FullName, date.FullName, default)[0] is { Name: "客户", IsDirectory: true } &&
            ArchiveDirectory.Read(workspace.FullName, nested.FullName, default).Single().Path == slides,
            "Archive browsing must remain shallow at each level and sort folders ahead of files.");
        Require(ArchiveDirectory.RelativePath(workspace.FullName, isolated) is null,
            "A sibling workspace with the same path prefix must be outside the archive.");

        string config = Path.Combine(directory, "tag-check.json");
        var tags = new FileTagsStore(config);
        Require(tags.Search(workspace.FullName, "", default).Files.Length == 0 && !File.Exists(config),
            "Searching must not create the configuration.");
        tags.SaveTags(workspace.FullName, slides, [" test1 ", "TEST1", "", "test2", "演示"]);
        tags.SaveTags(workspace.FullName, existing, ["signed"]);
        tags.SaveTags(other.FullName, isolated, ["test3"]);
        tags = new(config);
        var matches = tags.Search(workspace.FullName, "TEST", default);
        Require(matches.MatchingTags.SequenceEqual(["test1", "test2"]) && matches.Files.Single().Path == slides &&
            matches.Files.Single().Tags.SequenceEqual(["test1", "test2", "演示"]) &&
            tags.Search(workspace.FullName, "", default).Files.Length == 2 &&
            tags.Search(other.FullName, "test", default).Files.Single().Path == isolated,
            "Tag search must ignore case, deduplicate files and scope results to the active workspace.");
        File.Move(isolated, isolated + ".renamed");
        Require(tags.Search(other.FullName, "test", default).Files.Length == 0,
            "Externally renamed files must be hidden.");
        File.Move(isolated + ".renamed", isolated);
        Require(tags.Search(other.FullName, "test", default).Files.Single().Path == isolated,
            "The config must retain the saved path when a file disappears.");
        tags.RecordMoves(workspace.FullName, [
            new(slides, MoveOutcome.Skipped, existing, null),
            new(slides, MoveOutcome.Failed, existing, "failed")
        ]);
        Require(tags.Search(workspace.FullName, "test", default).Files.Single().Path == slides,
            "Skipped and failed moves must leave tags at their original paths.");

        var move = Move([slides], PetSettings.Defaults() with { WorkingDirectory = workspace.FullName }).Single();
        VerifyMoved(move, date.FullName, "incoming slides");
        tags.RecordMoves(workspace.FullName, [move]);
        tags = new(config);
        Require(move.Destination != existing && File.ReadAllText(existing) == "existing slides" &&
            tags.ReadTags(workspace.FullName, existing).SequenceEqual(["signed"]) &&
            tags.Search(workspace.FullName, "test", default).Files.Single().Path == move.Destination,
            "Tag migration must follow the real Shell-renamed file and preserve the existing file's tags.");
        tags.SaveTags(workspace.FullName, move.Destination!, []);
        Require(tags.Search(workspace.FullName, "test", default).Files.Length == 0,
            "Removing every tag should remove the file from search results.");
        string child = Write(nested.FullName, "子文件.txt", "nested");
        var batch = tags.AddTagsToFolder(workspace.FullName, date.FullName, [" signed ", "SIGNED", "月报"]);
        tags = new(config);
        Require(batch == new TagBatchResult(3, 0, 0) &&
            tags.ReadTags(workspace.FullName, existing).SequenceEqual(["signed", "月报"]) &&
            tags.ReadTags(workspace.FullName, budget).SequenceEqual(["signed", "月报"]) &&
            tags.ReadTags(workspace.FullName, child).Length == 0 &&
            tags.ReadTags(other.FullName, isolated).SequenceEqual(["test3"]),
            "Folder tagging must merge tags, persist them and leave deeper files and other workspaces alone.");
        Require(tags.AddTagsToFolder(workspace.FullName, date.FullName, ["SIGNED", " 月报 "]) ==
            new TagBatchResult(0, 3, 0), "Repeating a batch must report unchanged files without duplicating tags.");
        var empty = date.CreateSubdirectory("空目录");
        Require(tags.AddTagsToFolder(workspace.FullName, empty.FullName, ["月报"]) == default,
            "An empty folder must report zero files.");
        Console.WriteLine("PASS archive enumeration, scoped fuzzy tag search, persistence and Shell rename migration");
        Console.WriteLine("PASS atomic folder tag merge, case-insensitive repeat, empty folder and bounded scope");
    }

    private static void CheckRecentFiles(string directory)
    {
        var path = Path.Combine(directory, "recent-check.json");
        var history = new RecentFilesStore(path);
        string workspace = Path.Combine(directory, "workspace");
        string other = Path.Combine(directory, "other");
        string slides = Path.Combine(workspace, "Office", "报告 (2).PPT");
        string document = Path.Combine(workspace, "Office", "说明.docx");
        var earlier = DateTimeOffset.Now.AddMinutes(-20);
        history.RecordMoves(workspace, [
            new("original.ppt", MoveOutcome.Moved, slides, null),
            new("untouched.docx", MoveOutcome.Skipped, null, null),
            new("failed.png", MoveOutcome.Failed, Path.Combine(workspace, "failed.png"), null)
        ], earlier);
        history.RecordMoves(other, [new("other.txt", MoveOutcome.Moved, Path.Combine(other, "other.txt"), null)], earlier);
        history.RecordMoves(workspace + Path.DirectorySeparatorChar, [
            new("explanation.docx", MoveOutcome.Moved, document, null),
            new("original.ppt", MoveOutcome.Moved, slides, null)
        ], earlier.AddMinutes(10));

        var stored = new RecentFilesStore(path).ForWorkspace(workspace);
        Require(stored.Select(file => file.TargetPath).SequenceEqual([document, slides]) &&
            stored.All(file => file.CollectedAt == earlier.AddMinutes(10)),
            "Recent history must retain only successful destinations, update duplicates and stay scoped after reload.");
        var word = HomeWindow.FileRow.From(stored[0]);
        var powerpoint = HomeWindow.FileRow.From(stored[1]);
        Require(word is { IconKind: "Word", IconLabel: "DOCX", Folder: "Office" } &&
            powerpoint is { IconKind: "Slides", IconLabel: "PPT", Name: "报告 (2).PPT" },
            "The actual renamed file and its format must be reflected in the home row.");
        Console.WriteLine("PASS workspace-scoped recent history, newest order, and file-type icons");

        string favoritesPath = Path.Combine(directory, "favorite-check.json");
        var favorites = new FavoriteFilesStore(favoritesPath);
        Require(favorites.Toggle(stored[1]), "Starring a file must add it to favorites.");
        var newer = Enumerable.Range(1, 31).Select(index =>
            new FileMoveResult($"new-{index}.txt", MoveOutcome.Moved, Path.Combine(other, $"new-{index}.txt"), null))
            .ToArray();
        history.RecordMoves(other, newer, earlier.AddMinutes(15));
        var reloadedFavorites = new FavoriteFilesStore(favoritesPath);
        var fullHistory = new RecentFilesStore(path);
        Require(fullHistory.ForWorkspace(workspace).Count == 0 && fullHistory.ForWorkspace(other).Count == 30 &&
            reloadedFavorites.Files.Single().TargetPath == slides,
            "Favorites must survive application reload and eviction from the recent history for any workspace.");
        Require(fullHistory.FindCollectedAt(workspace.ToUpperInvariant(), slides.ToUpperInvariant()) == earlier.AddMinutes(10) &&
            fullHistory.FindCollectedAt(other, slides) is null,
            "A renamed destination must retain its collection time across reload and beyond the last 30 entries.");
        string rearchived = Path.Combine(other, "Office", "报告 (3).PPT");
        fullHistory.RecordMoves(other, [new(slides, MoveOutcome.Moved, rearchived, null)], earlier.AddMinutes(20));
        var reloadedHistory = new RecentFilesStore(path);
        Require(reloadedHistory.FindCollectedAt(workspace, slides) is null &&
            reloadedHistory.FindCollectedAt(other, rearchived) == earlier.AddMinutes(20),
            "A successful rearchive must update the collection time to the actual destination.");
        Require(!reloadedFavorites.Toggle(stored[1]) && new FavoriteFilesStore(favoritesPath).Files.Count == 0,
            "Unstarring must remove the persisted favorite.");
        Console.WriteLine("PASS independent favorite persistence and removal after recent history rolls over");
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

        var monthly = settings with
        {
            Groups = settings.Groups.Select(group => group.Name == "Office" ? group with { ArchiveMode = ArchiveMode.Monthly } : group).ToArray(),
            OtherArchiveMode = ArchiveMode.Monthly
        };
        string newSlides = Write(incoming.FullName, "test.ppt", "new monthly file");
        string misc = Write(incoming.FullName, "说明", "monthly fallback");
        string monthlyOffice = Path.Combine(office.FullName, "202601");
        var firstMonthly = Move([newSlides, misc], monthly);
        VerifyMoved(firstMonthly[0], monthlyOffice, "new monthly file");
        VerifyMoved(firstMonthly[1], Path.Combine(work.FullName, "其他", "202601"), "monthly fallback");
        var tagStore = new FileTagsStore(Path.Combine(directory, "monthly-tags.json"));
        tagStore.SaveTags(work.FullName, archived, ["保留"]);
        var refeedMonth = ArchiveDay.AddMonths(1);
        string february = Directory.CreateDirectory(Path.Combine(office.FullName, "202602")).FullName;
        string conflicting = Write(february, "test.ppt", "existing February file");
        var refeed = Move([archived], monthly, refeedMonth).Single();
        VerifyMoved(refeed, february, "first");
        tagStore.RecordMoves(work.FullName, [refeed]);
        Require(refeed.Destination != conflicting && File.ReadAllText(conflicting) == "existing February file" &&
            tagStore.Search(work.FullName, "保留", default).Files.Single().Path == refeed.Destination &&
            Move([refeed.Destination!], monthly, refeedMonth.AddMonths(1)).Single().Outcome == MoveOutcome.Skipped &&
            !Directory.Exists(Path.Combine(office.FullName, "202603")),
            "When changing modes a refeed must use the new drop date and migrate labels to the collision name, then skip same-mode refeeds.");
        var backToDaily = Move([refeed.Destination!], settings, refeedMonth.AddMonths(1)).Single();
        VerifyMoved(backToDaily, Path.Combine(office.FullName, "20260301"), "first");
        Console.WriteLine("PASS monthly and fallback routing, period changes, same-mode skip and label migration");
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
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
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
        CheckDropTagPrompt(directory);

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
        var dialog = new SettingsWindow(settings, store.Save, null, new FileTagsStore(store.FileTagsPath));
        dialog.Loaded += (_, _) =>
        {
            CheckHelpWindow(dialog);
            var list = (ListBox)dialog.FindName("GroupList");
            var archive = (ComboBox)dialog.FindName("GroupArchivePicker");
            var otherArchive = (ComboBox)dialog.FindName("OtherArchivePicker");
            var prompt = (CheckBox)dialog.FindName("PromptForTagsCheck");
            var formats = (ItemsControl)dialog.FindName("ExtensionList");
            var picker = (ComboBox)dialog.FindName("ExtensionPicker");
            var add = (Button)dialog.FindName("AddExtensionButton");
            Require(list.SelectedIndex == 0 && archive.Items.Count == 3 &&
                Equals(archive.SelectedValue, ArchiveMode.Daily) && Equals(otherArchive.SelectedValue, ArchiveMode.Daily) &&
                prompt.IsChecked == false, "The three archive choices must default to daily with the tag prompt disabled.");
            archive.SelectedValue = ArchiveMode.Monthly;
            otherArchive.SelectedValue = ArchiveMode.None;
            prompt.IsChecked = true;
            var ppt = (ContentPresenter)formats.ItemContainerGenerator.ContainerFromItem(".ppt");
            var removePpt = (Button)System.Windows.Media.VisualTreeHelper.GetChild(ppt, 0);
            removePpt.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!formats.Items.Contains(".ppt") && dialog.AvailableExtensions.Contains(".ppt"),
                "Removing a chip should make its format available again.");
            picker.Text = ".unsaved";
            list.SelectedIndex = 1;
            Require(Equals(archive.SelectedValue, ArchiveMode.Daily) && picker.Text == "", "Selecting a different group must load its own settings.");
            picker.SelectedItem = ".ppt";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            picker.Text = "PNG";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(formats.Items.Cast<string>().Count(extension => extension == ".png") == 1 &&
                formats.Items.Contains(".ppt") && !dialog.AvailableExtensions.Contains(".ppt"),
                "A dropdown selection can be reassigned and duplicates must be rejected.");

            ((Button)dialog.FindName("AddGroupButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(list.SelectedIndex == 3 && Equals(archive.SelectedValue, ArchiveMode.Daily), "A new group should default to daily archives.");
            ((TextBox)dialog.FindName("GroupNameInput")).Text = "项目";
            picker.Text = "  ProjectData  ";
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)dialog.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Require(dialog.ShowDialog() == true, "The settings dialog should save edited groups.");
        var stored = store.Load(out _);
        var saved = stored.Groups;
        Require(stored.OtherArchiveMode == ArchiveMode.None && stored.PromptForTagsAfterDrop &&
            saved is [{ ArchiveMode: ArchiveMode.Monthly }, { ArchiveMode: ArchiveMode.Daily }, { ArchiveMode: ArchiveMode.Daily },
                    { Name: "项目", ArchiveMode: ArchiveMode.Daily }] &&
                !saved[0].Extensions.Contains(".ppt") && saved[1].Extensions.Contains(".ppt") &&
                saved[3].Extensions.SequenceEqual([".projectdata"]),
            "The dialog must persist date options and extension additions and removals.");
        Console.WriteLine("PASS archive choice, independent fallback, tag prompt setting and extension editor");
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
        var surface = (UIElement)window.FindName("PetSurface");
        var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent
        };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(doubleClick, 2);
        surface.RaiseEvent(doubleClick);
        Pump(140);
        var home = window.OwnedWindows.OfType<HomeWindow>().Single();
        var list = (ItemsControl)home.FindName("RecentList");
        var tabs = (TabControl)home.FindName("FileTabs");
        Require(home.IsVisible && tabs.SelectedIndex == 0 && list.Items.Count == 0 &&
            ((Button)home.FindName("OpenDirectoryButton")).IsEnabled,
            "Double-click must open the empty home with a usable workspace shortcut.");

        string sample = Write(directory, "drop.xlsx", "WPF drop");
        EnterFileTagsFromSettings(home, sample);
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
        Require(!window.OwnedWindows.OfType<FileTagsWindow>().Any(), "The default drop must leave the tag prompt off.");
        Require(list.Items is { Count: 1 } && list.Items[0] is HomeWindow.FileRow
            { TargetPath: var listedPath, IconLabel: "XLSX" } && listedPath == destination,
            "A successful drop must update the already open home with the actual destination.");
        var reopened = new RecentFilesStore(Path.Combine(directory, "recent-files.json")).ForWorkspace(directory);
        Require(reopened.Single().TargetPath == destination, "The real drop should also persist the recent entry.");
        string collectedTime = reopened.Single().CollectedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        EditTagsFromMenu(home, HomeFileButton(list, "RecentOpenButton"), "添加标签…", editor =>
        {
            Require(((TextBlock)editor.FindName("FileNameText")).Text == Path.GetRelativePath(directory, destination) &&
                ((ItemsControl)editor.FindName("TagList")).Items.Cast<string>().SequenceEqual(["test1", "test2"]),
                "The recent menu must preselect the actual destination and load its existing tags.");
            ((TextBox)editor.FindName("TagInput")).Text = "最近标签";
            Click((Button)editor.FindName("SaveTagsButton"));
            Require(((TextBlock)editor.FindName("TagStatus")).Text == "标签已保存。",
                "The recent menu must save the new tag.");
        });
        EditTagsFromMenu(home, HomeFileButton(list, "RecentOpenButton"), "详情…", editor =>
        {
            Require(((TextBlock)editor.FindName("CollectedAtText")).Text == collectedTime &&
                ((TextBlock)editor.FindName("FileNameText")).Text == destination &&
                ((ItemsControl)editor.FindName("TagList")).Items.Cast<string>().SequenceEqual(["test1", "test2", "最近标签"]),
                "Recent details must display the actual path, exact collection time and saved tags.");
        });
        HomeFileButton(list, "FavoriteButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(list.Items[0] is HomeWindow.FileRow { IsFavorite: true } &&
            new FavoriteFilesStore(Path.Combine(directory, "favorite-files.json")).Files.Single().TargetPath == destination,
            "The recent row's star must update and persist the successful destination.");
        tabs.SelectedIndex = 1;
        Require(list.Items.Count == 1 && list.Items[0] is HomeWindow.FileRow { IsFavorite: true },
            "The favorites tab must display the starred file.");
        string anotherWorkspace = Directory.CreateDirectory(Path.Combine(directory, "favorites-other-workspace")).FullName;
        home.Refresh(anotherWorkspace);
        EditTagsFromMenu(home, HomeFileButton(list, "RecentOpenButton"), "详情…", editor =>
        {
            Require(((TextBlock)editor.FindName("CollectedAtText")).Text == collectedTime &&
                ((ItemsControl)editor.FindName("TagList")).Items.Cast<string>().SequenceEqual(["test1", "test2", "最近标签"]),
                "Favorite details must use the same data after switching workspaces.");
            ((TextBox)editor.FindName("TagInput")).Text = "收藏标签";
            Click((Button)editor.FindName("SaveTagsButton"));
            Require(((TextBlock)editor.FindName("TagStatus")).Text == "标签已保存。", "Favorite details must save in their original workspace.");
        });
        home.Refresh(directory);

        CheckArchiveAndTagViews(home, directory, today, destination, collectedTime);
        tabs.SelectedIndex = 1;
        File.Delete(destination);
        EditTagsFromMenu(home, HomeFileButton(list, "RecentOpenButton"), "详情…", editor =>
        {
            Require(((TextBlock)editor.FindName("CollectedAtText")).Text == collectedTime &&
                ((TextBlock)editor.FindName("FileNameText")).Text == destination &&
                ((TextBlock)editor.FindName("TagStatus")).Text.Contains("文件已不可用") &&
                !((Button)editor.FindName("SaveTagsButton")).IsEnabled,
                "A missing favorite must retain its path and collection time in read-only details.");
        });
        HomeFileButton(list, "RecentOpenButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(list.Items.Count == 1 && ((TextBlock)home.FindName("NoticeText")).Text.Contains("找不到这个文件"),
            "A disappeared favorite must give a message and remain available to unstar.");
        HomeFileButton(list, "FavoriteButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(list.Items.Count == 0, "Unstarring from favorites must remove the row immediately.");
        tabs.SelectedIndex = 0;
        Require(list.Items.Count == 0, "A disappeared file must leave the recent quick-open list.");
        home.Close();
        Console.WriteLine("PASS WPF routed hover, cancel and drop through to real Shell move");
        Console.WriteLine("PASS desktop double-click, live home update, star actions and stale file handling");
    }

    private static void CheckDropTagPrompt(string directory)
    {
        string workspace = Directory.CreateDirectory(Path.Combine(directory, "drop-tag-prompt")).FullName;
        var store = new SettingsStore(Path.Combine(workspace, "settings.json"));
        var tags = new FileTagsStore(store.FileTagsPath);
        var defaults = PetSettings.Defaults();
        var settings = defaults with
        {
            WorkingDirectory = workspace,
            AlwaysOnTop = false,
            PromptForTagsAfterDrop = true,
            OtherArchiveMode = ArchiveMode.Monthly,
            Groups = defaults.Groups.Select(group => group with { ArchiveMode = ArchiveMode.Monthly }).ToArray()
        };
        var pet = new PetWindow(store, settings, null);
        pet.Show();
        try
        {
            string month = DateTime.Today.ToString("yyyyMM", CultureInfo.InvariantCulture);
            string office = Directory.CreateDirectory(Path.Combine(workspace, "Office", month)).FullName;
            string existing = Write(office, "slides.ppt", "existing");
            string incoming = Write(workspace, "slides.ppt", "new");
            string readme = Write(workspace, "说明", "other");
            string missing = Path.Combine(workspace, "不存在.txt");
            tags.SaveTags(workspace, incoming, ["existing tag"]);
            tags.SaveTags(workspace, existing, ["Batch"]);
            string sameLabel = Write(office, "同义标签.txt", "same tag");
            tags.SaveTags(workspace, sameLabel, ["BATCH"]);
            string removed = Write(office, "已删除.txt", "stale tag");
            tags.SaveTags(workspace, removed, ["stale label"]);
            File.Delete(removed);
            string anotherWorkspace = Directory.CreateDirectory(Path.Combine(directory, "selector-other-workspace")).FullName;
            tags.SaveTags(anotherWorkspace, Write(anotherWorkspace, "外部.txt", "out of scope"), ["other label"]);
            var status = (TextBlock)pet.FindName("StatusText");
            var blocker = new Window { Owner = pet, Width = 300, Height = 150 };
            Exception? blockerError = null;
            string[] savedTargets = [];
            blocker.Loaded += (_, _) => _ = blocker.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    Require(ComponentDispatcher.IsThreadModal, "The existing dialog must have entered its modal loop.");
                    WaitFor(() => status.Text.StartsWith("移动 2 项，跳过 1 项，失败 1 项"),
                        "The mixed batch must finish while the existing dialog is open.");
                    Pump(120);
                    Require(!pet.OwnedWindows.OfType<FileTagsWindow>().Any(), "The tag prompt must wait for the active dialog.");
                }
                catch (Exception ex) { blockerError = ex; }
                finally { blocker.Close(); }
            }, DispatcherPriority.Background);

            WithEditor(() =>
            {
                Drop(incoming, readme, existing, missing);
                blocker.ShowDialog();
            }, editor =>
            {
                Require(!blocker.IsVisible, "The tag prompt must open after the active dialog closes.");
                var list = (ListBox)editor.FindName("DropTargetList");
                savedTargets = list.Items.Cast<string>().Select(path => Path.Combine(workspace, path)).ToArray();
                Require(savedTargets.Length == 2 && !savedTargets.Contains(existing) && !savedTargets.Contains(missing) &&
                    savedTargets.Any(path => Path.GetDirectoryName(path) == office && File.ReadAllText(path) == "new") &&
                    savedTargets.Contains(Path.Combine(workspace, "其他", month, "说明")),
                    "The prompt must list only successful destinations, including the actual collision name.");

                var input = (ComboBox)editor.FindName("DropTagPicker");
                var add = (Button)editor.FindName("AddTagButton");
                var save = (Button)editor.FindName("SaveTagsButton");
                var result = (TextBlock)editor.FindName("TagStatus");
                WaitFor(() => input.ItemsSource is not null, "The drop picker must load existing tags.");
                Require(input.Items.Cast<string>().SequenceEqual(["Batch", "existing tag"]),
                    "The picker must offer sorted, deduplicated labels used by existing files in this workspace.");
                input.SelectedItem = "Batch";
                Click(add);
                input.Text = "BATCH";
                Click(add);
                input.Text = "月报";

                string before = File.ReadAllText(store.FileTagsPath);
                File.WriteAllText(store.FileTagsPath, "{");
                try
                {
                    Click(save);
                    WaitFor(() => result.Text.StartsWith("无法添加标签") && save.IsEnabled,
                        "A bad tag configuration must leave the prompt open for retry.");
                    Require(((ItemsControl)editor.FindName("TagList")).Items.Cast<string>().SequenceEqual(["Batch", "月报"]),
                        "The editor must retain normalized, deduplicated labels after a failure.");
                }
                finally { File.WriteAllText(store.FileTagsPath, before); }
                Click(save);
                WaitFor(() => !editor.IsVisible, "Saving tags must dismiss the prompt.");
            });
            if (blockerError is not null)
                throw blockerError;
            Require(status.Text.Contains("已更新 2 个文件") &&
                tags.Search(workspace, "batch", default).Files.Select(file => file.Path).ToHashSet()
                    .SetEquals([existing, sameLabel, .. savedTargets]) &&
                tags.ReadTags(workspace, existing).SequenceEqual(["Batch"]) &&
                tags.ReadTags(workspace, savedTargets.Single(path => Path.GetDirectoryName(path) == office))
                    .SequenceEqual(["existing tag", "Batch", "月报"]),
                "Successful batch tags must be searchable and preserve migrated tags.");

            string single = Write(workspace, "skip.xlsx", "skip tags");
            string archivedSingle = Path.Combine(office, "skip.xlsx");
            WithEditor(() => Drop(single), editor =>
            {
                Require(((ListBox)editor.FindName("DropTargetList")).Items.Count == 1,
                    "A single file must show its own tagging prompt.");
                ((ComboBox)editor.FindName("DropTagPicker")).Text = "不保存";
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, 0, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                };
                editor.RaiseEvent(escape);
                Require(!editor.IsVisible, "Escape must close the drop prompt.");
            });
            Require(File.Exists(archivedSingle) && tags.ReadTags(workspace, archivedSingle).Length == 0,
                "Skipping labels must keep the moved file and discard the draft.");
            Drop(archivedSingle, missing);
            WaitFor(() => status.Text.StartsWith("移动 0 项，跳过 1 项，失败 1 项"),
                "A zero-success batch must report its result.");
            Require(!pet.OwnedWindows.OfType<FileTagsWindow>().Any(), "No prompt should be created without a success.");
            Console.WriteLine("PASS post-drop tag prompt, modal ordering, actual destinations, save retry, search and Escape");
        }
        finally { pet.Close(); }

        void Drop(params string[] paths) => RaiseDropEvent(pet, DragDrop.PreviewDropEvent, new DataObject(DataFormats.FileDrop, paths));

        void WithEditor(Action start, Action<FileTagsWindow> edit)
        {
            bool done = false;
            Exception? failure = null;
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            watch.Tick += (_, _) =>
            {
                var editor = pet.OwnedWindows.OfType<FileTagsWindow>().SingleOrDefault(window => window.IsVisible);
                if (editor is null)
                    return;
                watch.Stop();
                try { edit(editor); }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    if (editor.IsVisible)
                        editor.Hide();
                    done = true;
                }
            };
            watch.Start();
            try
            {
                start();
                WaitFor(() => done, "The drop-tag prompt must open.");
            }
            finally { watch.Stop(); }
            if (failure is not null)
                throw failure;
        }
    }

    private static void EnterFileTagsFromSettings(HomeWindow home, string path)
    {
        var settingsSession = home.Dispatcher.InvokeAsync(() =>
        {
            var settings = home.OwnedWindows.OfType<SettingsWindow>().Single();
            try
            {
                var tagSession = home.Dispatcher.InvokeAsync(() =>
                {
                    var tags = settings.OwnedWindows.OfType<FileTagsWindow>().Single();
                    try
                    {
                        tags.SelectFile(path);
                        var input = (TextBox)tags.FindName("TagInput");
                        input.Text = " test1 ";
                        Click((Button)tags.FindName("AddTagButton"));
                        input.Text = "TEST1";
                        Click((Button)tags.FindName("AddTagButton"));
                        input.Text = "obsolete";
                        Click((Button)tags.FindName("AddTagButton"));
                        tags.UpdateLayout();
                        var tagList = (ItemsControl)tags.FindName("TagList");
                        var obsolete = VisualButtons(tagList).Single(button => button.DataContext as string == "obsolete");
                        Click(obsolete);
                        input.Text = "test2";
                        Click((Button)tags.FindName("SaveTagsButton"));
                        Require(((TextBlock)tags.FindName("TagStatus")).Text == "标签已保存。" &&
                            tagList.Items.Cast<string>().SequenceEqual(["test1", "test2"]),
                            "The label editor must trim, reject duplicate casing, remove a chip and save typed tags.");
                    }
                    finally
                    {
                        tags.Hide();
                    }
                }, DispatcherPriority.Background);
                Click((Button)settings.FindName("FileTagsButton"));
                tagSession.Task.GetAwaiter().GetResult();
            }
            finally
            {
                settings.Close();
            }
        }, DispatcherPriority.Background);
        Click((Button)home.FindName("HomeSettingsButton"));
        settingsSession.Task.GetAwaiter().GetResult();
    }

    private static void CheckArchiveAndTagViews(HomeWindow home, string workspace, string today, string destination, string collectedTime)
    {
        var tabs = (TabControl)home.FindName("FileTabs");
        var browse = (ListBox)home.FindName("BrowseList");
        var status = (TextBlock)home.FindName("BrowseStatus");
        var up = (Button)home.FindName("ArchiveUpButton");
        var crumbs = (ItemsControl)home.FindName("Breadcrumbs");
        var dayDirectory = Path.GetDirectoryName(destination)!;
        string deep = Directory.CreateDirectory(Path.Combine(dayDirectory, "子目录")).FullName;
        string doc = Write(deep, "记录.docx", "deep file");
        string peer = Write(dayDirectory, "同日.txt", "direct file");

        tabs.SelectedItem = home.FindName("ArchiveTab");
        ClickArchiveRow("Office");
        EditTagsFromMenu(home, GetArchiveRow(today), "批量添加标签…", editor =>
        {
            var target = (TextBlock)editor.FindName("FileNameText");
            Require(target.Text == Path.Combine("Office", today) &&
                !((Button)editor.FindName("ChooseFileButton")).IsVisible,
                "The folder menu must preselect the date folder in batch mode.");
            ((TextBox)editor.FindName("TagInput")).Text = "批次";
            Click((Button)editor.FindName("SaveTagsButton"));
            WaitFor(() => ((TextBlock)editor.FindName("TagStatus")).Text.Contains("已更新 2 个文件"),
                "The batch editor must show that both direct files were tagged.");
        });
        var fileTags = new FileTagsStore(Path.Combine(workspace, "file-tags.json"));
        Require(fileTags.ReadTags(workspace, peer).SequenceEqual(["批次"]) &&
            fileTags.ReadTags(workspace, doc).Length == 0, "The batch UI must leave the nested file untagged.");
        ClickArchiveRow(today);
        EditTagsFromMenu(home, GetArchiveRow(Path.GetFileName(destination)), "添加标签…", editor =>
        {
            var tagList = (ItemsControl)editor.FindName("TagList");
            Require(tagList.Items.Cast<string>().SequenceEqual(["test1", "test2", "最近标签", "收藏标签", "批次"]),
                "The file menu must preselect the file and load its recent and batch tags.");
            ((TextBox)editor.FindName("TagInput")).Text = "归档单选";
            Click((Button)editor.FindName("SaveTagsButton"));
            Require(((TextBlock)editor.FindName("TagStatus")).Text == "标签已保存。", "The file menu must save the new tag.");
        });
        EditTagsFromMenu(home, GetArchiveRow(Path.GetFileName(destination)), "详情…", editor =>
        {
            Require(((TextBlock)editor.FindName("CollectedAtText")).Text == collectedTime,
                "Archive details must show the same time as recents and favorites.");
            var tagList = (ItemsControl)editor.FindName("TagList");
            tagList.UpdateLayout();
            Click(VisualButtons(tagList).Single(button => button.DataContext as string == "收藏标签"));
            ((TextBox)editor.FindName("TagInput")).Text = "详情标签";
            Click((Button)editor.FindName("SaveTagsButton"));
        });
        ClickArchiveRow("子目录");
        WaitFor(() => browse.Items.Count == 1 && browse.Items[0] is HomeWindow.BrowseRow
            { Name: "记录.docx", IconLabel: "DOCX" } && crumbs.Items.Count == 4,
            "Archive navigation should lazily reach the nested file and render its icon and breadcrumbs.");
        EditTagsFromMenu(home, GetArchiveRow("记录.docx"), "详情…", editor =>
        {
            Require(((TextBlock)editor.FindName("CollectedAtText")).Text == "暂无收纳记录" &&
                ((Button)editor.FindName("SaveTagsButton")).IsEnabled,
                "A manually placed file must remain editable and show that it has no collection history.");
        });
        File.Delete(doc);
        Directory.Delete(deep);
        Click((Button)home.FindName("ArchiveRefreshButton"));
        WaitFor(() => status.Text.Contains("无法读取文件夹"), "Reading a deleted folder must show an inline error.");
        Require(up.IsEnabled, "The parent must be reachable from an archive error.");
        Click(up);
        WaitFor(() => browse.Items.Cast<HomeWindow.BrowseRow>().Any(row => row.Path == destination),
            "The up button must return to the date folder.");
        crumbs.UpdateLayout();
        Click(VisualButtons(crumbs).Single(button => button.Content as string == "工作目录"));
        WaitFor(() => !up.IsEnabled && crumbs.Items.Count == 1 &&
            browse.Items.Cast<HomeWindow.BrowseRow>().Any(row => row.Name == "Office"),
            "The root breadcrumb must return to the workspace.");

        tabs.SelectedItem = home.FindName("TagsTab");
        var query = (TextBox)home.FindName("TagQuery");
        var tags = (ItemsControl)home.FindName("MatchingTags");
        query.Text = "详情标签";
        WaitFor(() => browse.Items.Count == 1 && browse.Items[0] is HomeWindow.BrowseRow detail &&
            detail.Path == destination, "The label added from details must be searchable.");
        query.Text = "收藏标签";
        WaitFor(() => status.Text.Contains("没有匹配"), "The label removed in details must leave search.");
        query.Text = "最近标签";
        WaitFor(() => browse.Items.Count == 1 && browse.Items[0] is HomeWindow.BrowseRow recent &&
            recent.Path == destination, "The tag saved from the recent menu must be searchable.");
        query.Text = "批次";
        WaitFor(() => browse.Items.Count == 2 && tags.Items.Count == 1, "Both batch-tagged files must be searchable.");
        query.Text = "归档单选";
        WaitFor(() => browse.Items.Count == 1 && browse.Items[0] is HomeWindow.BrowseRow single &&
            single.Path == destination, "The tag added through the file context menu must be searchable.");
        query.Text = "不存在";
        query.Text = "TEST";
        WaitFor(() => tags.Items.Cast<string>().SequenceEqual(["test1", "test2"]) &&
            browse.Items.Count == 1 && browse.Items[0] is HomeWindow.BrowseRow row && row.Path == destination,
            "The newest fuzzy query must win and show both labels and one migrated file.");
        var second = Directory.CreateDirectory(Path.Combine(workspace, "new-workspace"));
        home.Refresh(second.FullName);
        WaitFor(() => tags.Items.Count == 0 && status.Text.Contains("没有匹配"),
            "Switching workspaces should isolate tag results.");
        home.Refresh(workspace);
        WaitFor(() => browse.Items.Count == 1 && tags.Items.Count == 2,
            "Returning to the workspace should restore both labels.");
        Console.WriteLine("PASS WPF settings tag editing, live drop migration, archive navigation and tag filtering");
        Console.WriteLine("PASS archive file and folder context menus, saved tag results and search");
        Console.WriteLine("PASS file details in recents, favorites and archive, including tag changes and collection time");

        void ClickArchiveRow(string name) => Click(GetArchiveRow(name));

        Button GetArchiveRow(string name)
        {
            HomeWindow.BrowseRow? item = null;
            WaitFor(() => (item = browse.Items.Cast<HomeWindow.BrowseRow>().FirstOrDefault(row => row.Name == name)) is not null,
                $"Archive row {name} must become available.");
            browse.ScrollIntoView(item);
            browse.UpdateLayout();
            var container = (ListBoxItem)browse.ItemContainerGenerator.ContainerFromItem(item);
            return VisualButtons(container).Single(button => button.Name == "BrowseOpenButton");
        }

    }

    private static void EditTagsFromMenu(HomeWindow home, Button button, string action, Action<FileTagsWindow> edit)
    {
        Require(ContextMenuService.GetIsEnabled(button), "The file row should enable its tagging menu.");
        var menu = button.ContextMenu;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
        try
        {
            MenuItem? item = null;
            WaitFor(() => (item = menu.Items.OfType<MenuItem>().FirstOrDefault(
                entry => entry.IsVisible && entry.Header as string == action)) is not null,
                "The context menu must offer the correct tagging action.");
            var session = home.Dispatcher.InvokeAsync(() =>
            {
                var editor = home.OwnedWindows.OfType<FileTagsWindow>().Single(window => window.IsVisible);
                try
                {
                    edit(editor);
                }
                finally
                {
                    editor.Hide();
                }
            }, DispatcherPriority.Background);
            item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitFor(() => session.Task.IsCompleted, "The tagging dialog must complete its test action.");
            session.Task.GetAwaiter().GetResult();
        }
        finally
        {
            menu.IsOpen = false;
        }
    }

    private static IEnumerable<Button> VisualButtons(DependencyObject element)
    {
        if (element is Button button)
            yield return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            foreach (var child in VisualButtons(VisualTreeHelper.GetChild(element, i)))
                yield return child;
        }
    }

    private static void WaitFor(Func<bool> ready, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (!ready() && DateTime.UtcNow < deadline)
            Pump(30);
        Require(ready(), message);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button HomeFileButton(ItemsControl list, string name)
    {
        list.UpdateLayout();
        var container = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
        return (Button)list.ItemTemplate.FindName(name, container);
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
