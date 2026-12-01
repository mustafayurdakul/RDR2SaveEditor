using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rdr2Save.Core;

namespace Rdr2Save.App;

public sealed partial class MainWindow
{
    void BuildNavigation()
    {
        var selectedOrder = (Nav.SelectedItem as NavigationViewItem)?.Tag as int?;
        while (Nav.MenuItems.Count > 1) Nav.MenuItems.RemoveAt(1);
        NavigationViewItem? reselect = null;
        if (groups.Count > 0) Nav.MenuItems.Add(new NavigationViewItemHeader { Content = "Completed missions" });
        foreach (var g in groups)
        {
            var item = new NavigationViewItem
            {
                Content = g.Name,
                Tag = g.Order,
                Icon = new FontIcon { Glyph = g.Glyph },
                InfoBadge = new InfoBadge { Value = g.Rows.Count },
            };
            ToolTipService.SetToolTip(item, g.Name);
            Nav.MenuItems.Add(item);
            if (g.Order == selectedOrder) reselect = item;
        }
        ChapterTiles.ItemsSource = groups;
        Nav.SelectedItem = reselect ?? overviewItem;
        ShowSelected();
    }

    void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) => ShowSelected();

    MissionGroup? SelectedGroup => (Nav.SelectedItem as NavigationViewItem)?.Tag is int order
        ? groups.FirstOrDefault(group => group.Order == order)
        : null;

    void ShowSelected()
    {
        var group = SelectedGroup;
        OverviewPanel.Visibility = group == null ? Visibility.Visible : Visibility.Collapsed;
        MissionsPanel.Visibility = group == null ? Visibility.Collapsed : Visibility.Visible;
        if (group == null) return;
        GroupTitle.Text = group.Name;
        GroupSummary.Text = group.Summary;
        GroupNote.Text = group.Note;
        GroupGoldButton.Visibility = group.Rows.Any(r => r.HasMedal) ? Visibility.Visible : Visibility.Collapsed;
        GroupGoldButton.Tag = group.Order;
        MissionList.ItemsSource = group.Rows;
    }

    void ChapterTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not int order) return;
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag is int o && o == order);
    }

    async void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == OpenFileItem) await OpenFile();
        else if (args.InvokedItemContainer == FindKeyItem) await FindKey();
    }

    void OnMissionChanged()
    {
        if (loading) return;
        foreach (var g in groups) g.Refresh();
        var current = SelectedGroup;
        if (current != null) GroupSummary.Text = current.Summary;
        UpdateTotals();
        UpdateSaveButton();
    }

    void AllGold_Click(object sender, RoutedEventArgs e) => SetGold(groups.SelectMany(g => g.Rows), "this save");

    async void EditObjectives_Click(object sender, RoutedEventArgs e)
    {
        if (dialogOpen || sender is not FrameworkElement { Tag: MissionRow row } || !row.HasObjectives) return;

        var selection = row.SelectedObjectives.ToHashSet();
        var summary = new TextBlock();
        void UpdateMedal()
        {
            int total = row.Entry.Objectives.Count;
            var medal = Missions.GradeObjectives(selection.Count, total);
            summary.Text = $"{medal} · {selection.Count} of {total} objectives";
            summary.Foreground = MedalStyle.Brush(medal);
        }

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(summary);
        foreach (var goal in row.Entry.Objectives)
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = goal.Label, TextWrapping = TextWrapping.Wrap },
                IsChecked = selection.Contains(goal.Id),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, goal.Label);
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) selection.Add(goal.Id);
                else selection.Remove(goal.Id);
                UpdateMedal();
            };
            panel.Children.Add(box);
        }
        UpdateMedal();
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = row.Title,
            Content = new ScrollViewer { Content = panel, HorizontalScrollMode = ScrollMode.Disabled },
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialogOpen = true;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) row.ApplyObjectives(selection);
        }
        finally { dialogOpen = false; }
    }

    void GroupGold_Click(object sender, RoutedEventArgs e)
    {
        if (GroupGoldButton.Tag is int order && groups.FirstOrDefault(g => g.Order == order) is { } g) SetGold(g.Rows, g.Name);
    }

    void SetGold(IEnumerable<MissionRow> rows, string where)
    {
        var changedRows = rows.Where(row => row.HasMedal && (row.Medal != Medal.Gold || row.CanCompleteObjectives)).ToList();
        foreach (var row in changedRows) row.CompleteGold();

        int changed = changedRows.Count;
        ShowStatus(InfoBarSeverity.Informational, changed == 0 ? "Nothing to change" : $"{changed} mission(s) set to gold",
            changed == 0 ? $"Every graded mission in {where} is already gold." : "Click Save to write the changes to the file.");
    }

    void UpdateTotals()
    {
        var all = groups.SelectMany(g => g.Rows).ToList();
        var rows = all.Where(r => r.Entry.Info?.Kind != MissionKind.CampRequest).ToList();
        int requests = all.Count - rows.Count;
        int Count(Medal medal) => rows.Count(r => r.HasMedal && r.Medal == medal);
        MissionTotals.Text = all.Count == 0
            ? "No completed missions."
            : $"{rows.Count} completed · {Count(Medal.Gold)} gold · {Count(Medal.Silver)} silver · " +
              $"{Count(Medal.Bronze)} bronze · {rows.Count(r => !r.HasMedal)} without medal" +
              (requests == 0 ? "" : requests == 1 ? " · 1 camp item request" : $" · {requests} camp item requests") +
              (goldRush is int g ? $" · Gold Rush achievement {g}/{Achievements.GoldRushGoal}" : "") +
              ". Pick a chapter to change medals; a new gold on a story or main side mission also advances Gold Rush, as in the game.";
    }
}
