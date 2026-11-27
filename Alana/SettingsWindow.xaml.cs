using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Alana;

public partial class SettingsWindow : Window
{
    private static readonly string[] CommonExtensions = PetSettings.Defaults().Groups
        .SelectMany(group => group.Extensions)
        .Concat([".7z", ".csv", ".flac", ".heif", ".m4a", ".mp3", ".ods", ".odt", ".pdf", ".psd", ".rar",
            ".rtf", ".tar", ".txt", ".wav", ".zip"])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private readonly ObservableCollection<GroupRow> groups;
    private readonly PetSettings original;
    private readonly Action<PetSettings> persist;
    private HelpWindow? helpWindow;

    internal SettingsWindow(PetSettings settings, Action<PetSettings> persist, string? warning)
    {
        original = settings;
        this.persist = persist;
        groups = new(settings.Groups.Select(group => new GroupRow
        {
            Name = group.Name,
            Extensions = new(group.Extensions),
            ArchiveByDate = group.ArchiveByDate
        }));
        InitializeComponent();
        SettingsWhale.Source = WhaleAnimation.IdleFrame;
        GroupList.ItemsSource = groups;
        RefreshExtensionOptions();
        if (groups.Count > 0)
            GroupList.SelectedIndex = 0;
        DirectoryText.Text = settings.WorkingDirectory ?? "";
        ValidationMessage.Text = warning ?? "";
    }

    internal PetSettings? UpdatedSettings { get; private set; }
    public ObservableCollection<string> AvailableExtensions { get; } = [];

    private void OpenHelp(object sender, RoutedEventArgs e)
    {
        if (helpWindow is { } open)
        {
            open.Activate();
            return;
        }

        helpWindow = new HelpWindow { Owner = this };
        helpWindow.Closed += (_, _) => helpWindow = null;
        helpWindow.Show();
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择工作目录" };
        if (Directory.Exists(DirectoryText.Text))
            dialog.InitialDirectory = DirectoryText.Text;
        if (dialog.ShowDialog(this) == true)
        {
            DirectoryText.Text = dialog.FolderName;
            ValidationMessage.Text = "";
        }
    }

    private void AddGroup(object sender, RoutedEventArgs e)
    {
        var row = new GroupRow();
        groups.Add(row);
        GroupList.SelectedItem = row;
        GroupList.ScrollIntoView(row);
        GroupNameInput.Focus();
    }

    private void RemoveGroup(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: GroupRow row })
            return;

        int index = groups.IndexOf(row);
        if (!groups.Remove(row))
            return;
        GroupList.SelectedIndex = Math.Min(index, groups.Count - 1);
        RefreshExtensionOptions();
        ValidationMessage.Text = "";
    }

    private void SelectGroup(object sender, SelectionChangedEventArgs e)
    {
        if (ExtensionPicker is not { } picker)
            return;
        picker.SelectedIndex = -1;
        picker.Text = "";
    }

    private void AddExtensionClick(object sender, RoutedEventArgs e) => AddExtension(ExtensionPicker);

    private void AddExtensionFromKeyboard(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not ComboBox { IsDropDownOpen: false } picker)
            return;

        e.Handled = true;
        AddExtension(picker);
    }

    private void AddExtension(ComboBox picker)
    {
        if (picker.DataContext is not GroupRow row)
            return;

        try
        {
            string extension = GroupRules.NormalizeExtension(picker.Text);
            var owner = groups.FirstOrDefault(group => group.Extensions.Contains(extension));
            if (owner is not null)
            {
                string groupName = string.IsNullOrWhiteSpace(owner.Name) ? "未命名分组" : owner.Name.Trim();
                ValidationMessage.Text = owner == row
                    ? $"{extension} 已在当前分组中。"
                    : $"{extension} 已在「{groupName}」中。先从该分组移除，再添加到这里。";
                return;
            }

            row.Extensions.Add(extension);
            picker.Text = "";
            RefreshExtensionOptions();
            ValidationMessage.Text = "";
            picker.Focus();
        }
        catch (ArgumentException ex)
        {
            ValidationMessage.Text = ex.Message;
        }
    }

    private void RemoveExtension(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string extension, Tag: GroupRow row } && row.Extensions.Remove(extension))
        {
            RefreshExtensionOptions();
            ValidationMessage.Text = "";
        }
    }

    private void RefreshExtensionOptions()
    {
        var assigned = groups.SelectMany(group => group.Extensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AvailableExtensions.Clear();
        foreach (string extension in CommonExtensions)
        {
            if (!assigned.Contains(extension))
                AvailableExtensions.Add(extension);
        }
    }

    private void SaveSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(DirectoryText.Text))
            {
                ValidationMessage.Text = "请选择一个可用的工作目录。";
                return;
            }

            var rules = GroupRules.Normalize(groups.Select(row =>
                new FormatGroup(row.Name, [.. row.Extensions], row.ArchiveByDate)));
            var settings = original with
            {
                WorkingDirectory = Path.GetFullPath(DirectoryText.Text),
                Groups = rules
            };
            persist(settings);
            UpdatedSettings = settings;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ValidationMessage.Text = ex.Message;
        }
    }

    public sealed class GroupRow : INotifyPropertyChanged
    {
        private string name = "";

        public string Name
        {
            get => name;
            set
            {
                if (name == value)
                    return;
                name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        public ObservableCollection<string> Extensions { get; init; } = [];
        public bool ArchiveByDate { get; set; } = true;

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
