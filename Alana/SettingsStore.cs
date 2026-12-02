using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Alana;

[JsonConverter(typeof(JsonStringEnumConverter<ArchiveMode>))]
public enum ArchiveMode { Daily, Monthly, None }

internal sealed record FormatGroup(string Name, string[] Extensions, ArchiveMode ArchiveMode = ArchiveMode.Daily)
{
    [JsonPropertyName("archiveByDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyArchiveByDate { get; init; }
}
internal sealed record DesktopPosition(int X, int Y);

internal sealed record PetSettings(
    string? WorkingDirectory, FormatGroup[] Groups, bool AlwaysOnTop, DesktopPosition? Position)
{
    public const string OtherGroup = "其他";
    public int Version { get; init; }
    public ArchiveMode OtherArchiveMode { get; init; } = ArchiveMode.Daily;
    public bool PromptForTagsAfterDrop { get; init; }

    public static PetSettings Defaults() => new(null,
    [
        new("Office", [".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx", ".pptm"]),
        new("图片", [".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".heic", ".avif", ".svg"]),
        new("视频", [".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".m4v", ".mpeg", ".mpg", ".flv"])
    ], true, null);
}

internal sealed class GroupRules
{
    private static readonly Regex DeviceName = new(
        @"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] ExtensionSeparators = [',', '，', ';', '；'];
    private readonly FormatGroup fallback;
    private readonly Dictionary<string, FormatGroup> groupsByExtension = new(StringComparer.OrdinalIgnoreCase);

    public static string NormalizeExtension(string value)
    {
        string extension = value.Trim();
        if (extension.StartsWith('.'))
            extension = extension[1..];

        if (extension.Length == 0 || extension.Contains('.') ||
            extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            extension.Any(char.IsWhiteSpace) || extension.IndexOfAny(ExtensionSeparators) >= 0)
        {
            throw new ArgumentException(extension.Length == 0
                ? "请选择或输入一个扩展名。"
                : $"「{value}」不是有效的单段扩展名。");
        }

        return "." + extension.ToLowerInvariant();
    }

    public static FormatGroup[] Normalize(IEnumerable<FormatGroup> groups)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PetSettings.OtherGroup };
        var extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<FormatGroup>();
        foreach (var group in groups)
        {
            string name = group.Name.Trim();
            if (name.Length == 0 || name.Length > 255 || name.EndsWith('.') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                DeviceName.IsMatch(name.Split('.')[0].TrimEnd()))
            {
                throw new ArgumentException($"「{name}」不是有效的分组目录名。");
            }

            if (!names.Add(name))
                throw new ArgumentException($"「{name}」已存在或是保留分组。");

            var groupExtensions = new List<string>();
            foreach (string value in group.Extensions)
            {
                string extension = NormalizeExtension(value);
                if (extensions.TryGetValue(extension, out var existingGroup))
                {
                    if (existingGroup == name)
                        continue;
                    throw new ArgumentException($"扩展名 {extension} 已属于「{existingGroup}」。");
                }

                extensions.Add(extension, name);
                groupExtensions.Add(extension);
            }

            if (groupExtensions.Count == 0)
                throw new ArgumentException($"请为「{name}」至少填写一个扩展名。");
            result.Add(group with { Name = name, Extensions = [.. groupExtensions] });
        }

        return [.. result];
    }

    public GroupRules(FormatGroup[] groups, ArchiveMode otherArchiveMode = ArchiveMode.Daily)
    {
        fallback = new(PetSettings.OtherGroup, [], otherArchiveMode);
        foreach (var group in groups)
        {
            foreach (string extension in group.Extensions)
                groupsByExtension.Add(extension, group);
        }
    }

    public FormatGroup GetGroup(string fileName)
    {
        string extension = Path.GetExtension(fileName);
        return extension.Length < fileName.Length && groupsByExtension.TryGetValue(extension, out var group)
            ? group
            : fallback;
    }
}

internal sealed class SettingsStore
{
    private const int CurrentVersion = 2;

    public SettingsStore() : this(Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Alana", "settings.json"))
    {
    }

    internal SettingsStore(string path) => filePath = path;

    private readonly string filePath;
    internal string RecentFilesPath => Path.Combine(Path.GetDirectoryName(filePath)!, "recent-files.json");
    internal string FavoriteFilesPath => Path.Combine(Path.GetDirectoryName(filePath)!, "favorite-files.json");
    internal string FileTagsPath => Path.Combine(Path.GetDirectoryName(filePath)!, "file-tags.json");

    public PetSettings Load(out string? warning)
    {
        warning = null;
        try
        {
            var settings = LocalJsonFile.Read<PetSettings>(filePath);
            if (settings?.Groups is null || settings.Groups.Any(group =>
                    group?.Name is null || group.Extensions is null ||
                    group.Extensions.Any(extension => extension is null)))
                throw new JsonException("配置缺少有效的文件分组。");

            if (settings.WorkingDirectory is { } directory)
            {
                if (!Path.IsPathFullyQualified(directory))
                    throw new JsonException("工作目录必须是绝对路径。");
                _ = Path.GetFullPath(directory);
            }

            var groups = GroupRules.Normalize(settings.Groups.Select(group => group with
            {
                ArchiveMode = settings.Version >= CurrentVersion
                    ? group.ArchiveMode
                    : group.LegacyArchiveByDate == false ? ArchiveMode.None : ArchiveMode.Daily,
                LegacyArchiveByDate = null
            }));
            if (groups.Any(group => !Enum.IsDefined(group.ArchiveMode)) || !Enum.IsDefined(settings.OtherArchiveMode))
                throw new JsonException("配置中的归档方式无效。");
            return settings with { Groups = groups, Version = Math.Max(settings.Version, CurrentVersion) };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return PetSettings.Defaults();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            warning = $"无法读取之前的设置。{ex.Message}";
            return PetSettings.Defaults();
        }
    }

    public void Save(PetSettings settings)
    {
        var updated = settings with { Version = Math.Max(settings.Version, CurrentVersion) };
        LocalJsonFile.Write(filePath, updated);
    }
}

internal static class LocalJsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static T? Read<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);

    public static void Write<T>(string path, T value)
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(value, Options));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Preserve any error from the original write.
            }
        }
    }
}
