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
    private const int MaximumEntries = 30;
    private RecentFile[]? entries;

    public IReadOnlyList<RecentFile> ForWorkspace(string? workingDirectory)
    {
        if (workingDirectory is null)
            return [];

        string workspace = Path.TrimEndingDirectorySeparator(workingDirectory);
        return (entries ??= Load()).Where(entry =>
            string.Equals(entry.Workspace, workspace, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public void RecordMoves(string workingDirectory, IReadOnlyList<FileMoveResult> results, DateTimeOffset collectedAt)
    {
        string workspace = Path.TrimEndingDirectorySeparator(workingDirectory);
        var collected = results.Where(result => result is { Outcome: MoveOutcome.Moved, Destination: not null })
            .Select(result => new RecentFile(workspace, result.Destination!, collectedAt))
            .ToArray();
        if (collected.Length == 0)
            return;

        entries = collected.Concat(entries ??= Load())
            .DistinctBy(entry => entry.TargetPath, StringComparer.OrdinalIgnoreCase)
            .Take(MaximumEntries)
            .ToArray();
        LocalJsonFile.Write(path, entries);
    }

    private RecentFile[] Load()
    {
        try
        {
            return (LocalJsonFile.Read<RecentFile[]>(path) ?? [])
                .Where(RecentFile.HasAbsolutePaths)
                .Take(MaximumEntries)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
