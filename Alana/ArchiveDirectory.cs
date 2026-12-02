using System.IO;

namespace Alana;

internal sealed record ArchiveEntry(string Name, string Path, bool IsDirectory, bool IsLink);

internal static class ArchiveDirectory
{
    public static string NormalizeRoot(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static string? RelativePath(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative == ".." || relative.StartsWith(@"..\", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null : relative;
    }

    public static ArchiveEntry[] Read(string root, string path, CancellationToken cancellationToken)
    {
        VerifyPath(root, path, directory: true);
        var entries = new List<ArchiveEntry>();
        foreach (var child in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(new(child.Name, child.FullName,
                child.Attributes.HasFlag(FileAttributes.Directory), IsLink(child)));
        }
        return entries.OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public static void VerifyPath(string root, string path, bool directory)
    {
        string relative = RelativePath(root, path) ?? throw new IOException("请选择工作目录内的项目。");
        if (relative == ".")
        {
            if (directory && Directory.Exists(root))
                return;
            throw new IOException(directory ? "工作目录不可用，请在设置中重新选择。" : "请选择一个文件。");
        }

        string[] segments = relative.Split(Path.DirectorySeparatorChar);
        string current = root;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            bool mustBeDirectory = directory || i < segments.Length - 1;
            FileAttributes attributes = File.GetAttributes(current);
            if (attributes.HasFlag(FileAttributes.Directory) != mustBeDirectory)
                throw new IOException(mustBeDirectory ? "找不到这个文件夹。" : "请选择一个文件。");

            FileSystemInfo item = mustBeDirectory ? new DirectoryInfo(current) : new FileInfo(current);
            if (IsLink(item))
                throw new IOException("归档仅支持工作目录中的实际文件和文件夹，此项目包含链接。");
        }
    }

    private static bool IsLink(FileSystemInfo item) =>
        item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.LinkTarget is not null;
}
