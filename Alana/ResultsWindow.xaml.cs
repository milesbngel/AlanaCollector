using System.Windows;

namespace Alana;

public partial class ResultsWindow : Window
{
    internal ResultsWindow(IReadOnlyList<FileMoveResult> results)
    {
        InitializeComponent();
        SummaryText.Text = Summarize(results);
        DetailsText.Text = string.Join("\n\n", results.Select(Describe));
    }

    internal static string Summarize(IReadOnlyList<FileMoveResult> results) =>
        $"移动 {results.Count(result => result.Outcome == MoveOutcome.Moved)} 项，" +
        $"跳过 {results.Count(result => result.Outcome == MoveOutcome.Skipped)} 项，" +
        $"失败 {results.Count(result => result.Outcome == MoveOutcome.Failed)} 项";

    private static string Describe(FileMoveResult result)
    {
        string status = result.Outcome switch
        {
            MoveOutcome.Moved => "已移动",
            MoveOutcome.Skipped => "已跳过",
            _ => "失败"
        };
        string text = $"【{status}】{result.Source}";
        if (result.Destination is not null)
            text += $"\n位置　{result.Destination}";
        if (result.Reason is not null)
            text += $"\n{result.Reason}";
        return text;
    }

    private void CloseResults(object sender, RoutedEventArgs e) => Close();
}
