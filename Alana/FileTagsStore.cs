using System.IO;
using System.Text.Json;

namespace Alana;

internal sealed record TaggedFile(string Workspace, string RelativePath, string[] Tags)
{
    internal string Path => System.IO.Path.Combine(Workspace, RelativePath);
}

internal sealed record TagSearchResult(string[] MatchingTags, TaggedFile[] Files);
internal readonly record struct TagBatchResult(int Updated, int Unchanged, int Skipped);

internal sealed class FileTagsStore(string path)
{
    private readonly object gate = new();
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    public string[] ReadTags(string workspace, string filePath)
    {
        workspace = ArchiveDirectory.NormalizeRoot(workspace);
        ArchiveDirectory.VerifyPath(workspace, filePath, directory: false);
        string relative = ArchiveDirectory.RelativePath(workspace, filePath)!;
        lock (gate)
            return Read().FirstOrDefault(file => SameFile(file, workspace, relative))?.Tags ?? [];
    }

    public void SaveTags(string workspace, string filePath, IEnumerable<string> tags)
    {
        workspace = ArchiveDirectory.NormalizeRoot(workspace);
        ArchiveDirectory.VerifyPath(workspace, filePath, directory: false);
        string relative = ArchiveDirectory.RelativePath(workspace, filePath)!;
        string[] normalized = NormalizeTags(tags);
        lock (gate)
        {
            var files = Read().Where(file => !SameFile(file, workspace, relative)).ToList();
            if (normalized.Length > 0)
                files.Add(new(workspace, relative, normalized));
            LocalJsonFile.Write(path, files);
        }
    }

    public TagBatchResult AddTagsToFolder(string workspace, string folderPath, IEnumerable<string> tags)
    {
        workspace = ArchiveDirectory.NormalizeRoot(workspace);
        ArchiveDirectory.VerifyPath(workspace, folderPath, directory: true);
        return AddTags(workspace, Directory.GetFiles(folderPath), tags);
    }

    public TagBatchResult AddTags(string workspace, IEnumerable<string> filePaths, IEnumerable<string> tags)
    {
        workspace = ArchiveDirectory.NormalizeRoot(workspace);
        string[] additions = NormalizeTags(tags);
        if (additions.Length == 0)
            return default;

        var paths = filePaths.Distinct(IgnoreCase).ToArray();
        if (paths.Length == 0)
            return default;

        lock (gate)
        {
            var files = Read().ToList();
            var indexes = new Dictionary<string, int>(IgnoreCase);
            for (int i = 0; i < files.Count; i++)
            {
                if (IgnoreCase.Equals(files[i].Workspace, workspace))
                    indexes[files[i].RelativePath] = i;
            }

            int updated = 0, unchanged = 0, skipped = 0;
            foreach (string filePath in paths)
            {
                try
                {
                    ArchiveDirectory.VerifyPath(workspace, filePath, directory: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                    continue;
                }

                string relative = ArchiveDirectory.RelativePath(workspace, filePath)!;
                if (indexes.TryGetValue(relative, out int i))
                {
                    var existing = files[i];
                    if (additions.All(tag => existing.Tags.Contains(tag, IgnoreCase)))
                    {
                        unchanged++;
                        continue;
                    }
                    files[i] = existing with { Tags = existing.Tags.Union(additions, IgnoreCase).ToArray() };
                }
                else
                {
                    indexes[relative] = files.Count;
                    files.Add(new(workspace, relative, additions));
                }
                updated++;
            }

            if (updated > 0)
                LocalJsonFile.Write(path, files);
            return new(updated, unchanged, skipped);
        }
    }

    private static string[] NormalizeTags(IEnumerable<string> tags) =>
        tags.Select(tag => tag.Trim()).Where(tag => tag.Length > 0).Distinct(IgnoreCase).ToArray();

    public TagSearchResult Search(string workspace, string query, CancellationToken cancellationToken)
    {
        workspace = ArchiveDirectory.NormalizeRoot(workspace);
        ArchiveDirectory.VerifyPath(workspace, workspace, directory: true);
        query = query.Trim();
        TaggedFile[] snapshot;
        lock (gate)
            snapshot = Read();

        var files = new List<TaggedFile>();
        var matchingTags = new SortedSet<string>(IgnoreCase);
        foreach (var file in snapshot.Where(file => IgnoreCase.Equals(file.Workspace, workspace)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] matches = file.Tags.Where(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
                continue;
            try
            {
                ArchiveDirectory.VerifyPath(workspace, file.Path, directory: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the configuration so a missing file can appear again at its saved path.
                continue;
            }
            files.Add(file);
            matchingTags.UnionWith(matches);
        }
        return new([.. matchingTags], files.OrderBy(file => file.RelativePath, IgnoreCase).ToArray());
    }

    public void RecordMoves(string receivingWorkspace, IReadOnlyList<FileMoveResult> results)
    {
        var moves = new Dictionary<string, string>(IgnoreCase);
        foreach (var result in results)
        {
            if (result is { Outcome: MoveOutcome.Moved, Destination: { } destination })
                moves[result.Source] = destination;
        }
        if (moves.Count == 0)
            return;

        receivingWorkspace = ArchiveDirectory.NormalizeRoot(receivingWorkspace);
        lock (gate)
        {
            var existing = Read();
            var updated = existing.Where(file => !moves.ContainsKey(file.Path)).ToList();
            if (updated.Count == existing.Length)
                return;

            foreach (var file in existing)
            {
                if (!moves.TryGetValue(file.Path, out string? destination))
                    continue;
                string workspace = file.Workspace;
                string? relative = ArchiveDirectory.RelativePath(workspace, destination);
                if (relative is null)
                {
                    workspace = receivingWorkspace;
                    relative = ArchiveDirectory.RelativePath(workspace, destination);
                }
                if (relative is null || relative == ".")
                    continue;

                int index = updated.FindIndex(entry => SameFile(entry, workspace, relative));
                if (index < 0)
                    updated.Add(new(workspace, relative, file.Tags));
                else
                    updated[index] = updated[index] with { Tags = updated[index].Tags.Concat(file.Tags).Distinct(IgnoreCase).ToArray() };
            }
            LocalJsonFile.Write(path, updated);
        }
    }

    private TaggedFile[] Read()
    {
        try
        {
            var files = LocalJsonFile.Read<TaggedFile[]>(path);
            if (files is null || files.Any(file => file?.Workspace is null || file.RelativePath is null ||
                file.Tags is null || file.Tags.Any(string.IsNullOrWhiteSpace) ||
                !IsValidPath(file)))
                throw new JsonException("标签配置无效。");
            return files;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static bool IsValidPath(TaggedFile file)
    {
        try
        {
            return Path.IsPathFullyQualified(file.Workspace) &&
                !Path.IsPathRooted(file.RelativePath) && !file.RelativePath.Contains(':') &&
                IgnoreCase.Equals(file.Workspace, ArchiveDirectory.NormalizeRoot(file.Workspace)) &&
                file.RelativePath != "." &&
                IgnoreCase.Equals(file.RelativePath, ArchiveDirectory.RelativePath(file.Workspace, file.Path));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool SameFile(TaggedFile file, string workspace, string relative) =>
        IgnoreCase.Equals(file.Workspace, workspace) && IgnoreCase.Equals(file.RelativePath, relative);
}
