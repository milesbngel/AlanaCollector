using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Alana;

internal enum MoveOutcome { Moved, Skipped, Failed }

internal sealed record FileMoveResult(string Source, MoveOutcome Outcome, string? Destination, string? Reason);

internal static class FileSorter
{
    private const string ArchiveDateFormat = "yyyyMMdd";

    public static Task<IReadOnlyList<FileMoveResult>> MoveAsync(
        string[] paths, PetSettings settings, DateOnly receivedOn, nint owner)
    {
        string dateFolder = receivedOn.ToString(ArchiveDateFormat, CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<IReadOnlyList<FileMoveResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        // Shell file operations use COM and run on an STA separate from the WPF dispatcher.
        var worker = new Thread(() =>
        {
            try
            {
                var rules = new GroupRules(settings.Groups);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var results = new List<FileMoveResult>(paths.Length);
                foreach (string path in paths)
                    results.Add(MoveOne(path, settings.WorkingDirectory, rules, dateFolder, seen, owner));
                completion.SetResult(results);
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Alana file moves"
        };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }

    private static FileMoveResult MoveOne(
        string path, string? root, GroupRules rules, string dateFolder, HashSet<string> seen, nint owner)
    {
        string? movedTo = null;
        try
        {
            if (!Path.IsPathFullyQualified(path))
                throw new IOException("无法识别文件的绝对路径。");

            string source = Path.GetFullPath(path);
            if (!seen.Add(source))
                return new(path, MoveOutcome.Skipped, null, "本次投喂已处理该路径。");
            if ((File.GetAttributes(source) & FileAttributes.Directory) != 0)
                return new(path, MoveOutcome.Skipped, null, "文件夹已跳过。");
            if (root is null || !Directory.Exists(root))
                throw new IOException("工作目录不可用，请重新选择文件夹。");

            FormatGroup group = rules.GetGroup(Path.GetFileName(source));
            string groupDirectory = Path.Combine(root, group.Name);
            string sourceDirectory = Path.GetDirectoryName(source)!;
            bool alreadySorted = group.ArchiveByDate
                ? IsDatedSubdirectory(sourceDirectory, groupDirectory)
                : string.Equals(sourceDirectory, groupDirectory, StringComparison.OrdinalIgnoreCase);
            if (alreadySorted)
                return new(path, MoveOutcome.Skipped, source, "文件已在该分组目录中。");

            var target = Directory.CreateDirectory(groupDirectory);
            if (target.LinkTarget is not null)
                throw new IOException($"分组目录「{group.Name}」是链接。请选择其他工作目录或分组名。");

            if (group.ArchiveByDate)
            {
                target = target.CreateSubdirectory(dateFolder);
                if (target.LinkTarget is not null)
                    throw new IOException($"日期目录「{group.Name}\\{dateFolder}」是链接，无法归档。");
            }

            movedTo = ShellFileMove.Move(source, target.FullName, owner);
            if (File.Exists(source))
                return new(path, MoveOutcome.Failed, movedTo, "目标文件已生成，源文件仍存在。请检查两个位置。");
            if (!File.Exists(movedTo))
                return new(path, MoveOutcome.Failed, movedTo, "无法验证移动后的文件，请检查目标路径。");
            return new(path, MoveOutcome.Moved, movedTo, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            return new(path, MoveOutcome.Failed, movedTo, ex.Message);
        }
    }

    private static bool IsDatedSubdirectory(string path, string groupDirectory) =>
        string.Equals(Path.GetDirectoryName(path), groupDirectory, StringComparison.OrdinalIgnoreCase) &&
        DateOnly.TryParseExact(Path.GetFileName(path), ArchiveDateFormat,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
