using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using WorkMemo.Core;

namespace WorkMemo.Desktop;

public partial class ReminderWindow : Window
{
    private readonly Action _dismiss;
    private readonly Action _snooze;
    public ReminderWindow(Action dismiss, Action snooze)
    {
        _dismiss = dismiss;
        _snooze = snooze;
        InitializeComponent();
        Loaded += (_, _) => Position();
        SizeChanged += (_, _) => { if (IsLoaded) Position(); };
    }

    public void Update(IReadOnlyList<WorkItem> items)
    {
        Heading.Text = items.Count == 1 ? "待办已到期" : $"{items.Count} 项待办已到期";
        Details.Text = string.Join("\n", items.Take(5).Select(x =>
            "• " + (x.Title.Length > 42 ? x.Title[..42] + "…" : x.Title)));
        if (items.Count > 5) Details.Text += $"\n另有 {items.Count - 5} 项，可在任务清单查看。";
    }

    private void Position()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - ActualWidth) / 2);
        Top = area.Top + 24;
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => _dismiss();
    private void Snooze_Click(object sender, RoutedEventArgs e) => _snooze();
}
