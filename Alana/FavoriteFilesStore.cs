using System.IO;

namespace Alana;

internal sealed class FavoriteFilesStore(string path)
{
    private RecentFile[]? entries;

    public IReadOnlyList<RecentFile> Files => entries ??= Load();

    public bool Toggle(RecentFile file)
    {
        var others = Files.Where(entry =>
            !string.Equals(entry.TargetPath, file.TargetPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        bool isFavorite = others.Length == Files.Count;
        RecentFile[] updated = isFavorite ? [file, .. others] : others;
        LocalJsonFile.Write(path, updated);
        entries = updated;
        return isFavorite;
    }

    private RecentFile[] Load()
    {
        try
        {
            return (LocalJsonFile.Read<RecentFile[]>(path) ?? [])
                .Where(RecentFile.HasAbsolutePaths)
                .DistinctBy(entry => entry.TargetPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }
}
