using System.IO;
using System.Text.Json;

namespace Alana;

internal sealed record RecentFile(string Workspace, string TargetPath, DateTimeOffset CollectedAt)
{
    public static bool HasAbsolutePaths(RecentFile? file) =>
        file is { Workspace: not null, TargetPath: not null } &&
        Path.IsPathFullyQualified(file.Workspace) && Path.IsPathFullyQualified(file.TargetPath);
}

internal sealed class RecentFilesStore(string path)
{
    private const int RecentLimit = 30;
    private RecentFile[]? entries;

    public IReadOnlyList<RecentFile> ForWorkspace(string? workingDirectory)
    {
        if (workingDirectory is null)
            return [];

        string workspace = Path.TrimEndingDirectorySeparator(workingDirectory);
        return (entries ??= Load()).Take(RecentLimit).Where(entry =>
            string.Equals(entry.Workspace, workspace, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public DateTimeOffset? FindCollectedAt(string workingDirectory, string filePath)
    {
        string workspace = Path.TrimEndingDirectorySeparator(workingDirectory);
        return (entries ??= Load()).FirstOrDefault(entry => entry.CollectedAt != default &&
            string.Equals(entry.Workspace, workspace, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.TargetPath, filePath, StringComparison.OrdinalIgnoreCase))?.CollectedAt;
    }

    public void RecordMoves(string workingDirectory, IReadOnlyList<FileMoveResult> results, DateTimeOffset collectedAt)
    {
        string workspace = Path.TrimEndingDirectorySeparator(workingDirectory);
        var moves = results.Where(result => result is { Outcome: MoveOutcome.Moved, Destination: not null }).ToArray();
        if (moves.Length == 0)
            return;

        var sources = moves.Select(result => result.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = (entries ??= Load()).Where(entry => !sources.Contains(entry.TargetPath));
        entries = moves.Select(result => new RecentFile(workspace, result.Destination!, collectedAt)).Concat(existing)
            .DistinctBy(entry => entry.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        LocalJsonFile.Write(path, entries);
    }

    private RecentFile[] Load()
    {
        try
        {
            return (LocalJsonFile.Read<RecentFile[]>(path) ?? [])
                .Where(RecentFile.HasAbsolutePaths)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
