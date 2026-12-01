using System.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rdr2Save.Core;
using Windows.Globalization.NumberFormatting;

namespace Rdr2Save.App;

public sealed partial class MainWindow
{
    void UpdateEncountersHint()
    {
        const string basic = "How many different random encounters you completed. The completion % gives 0.2% for each, up to 25.";
        MatchListButton.Visibility = Visibility.Collapsed;
        if (save == null || listedEncounters is not int listed)
        {
            EncountersHint.Text = basic;
            return;
        }
        bool same = EncounterCount() == listed;
        EncountersHint.Text = basic + $" The save's own list has {listed} kinds done" +
            (same ? "." : "; the game always keeps this number equal to it. A different number only changes the completion %.");
        if (same || !EncountersBox.IsEnabled) return;
        MatchListButton.Content = $"Set to {listed}, as the game keeps it";
        MatchListButton.Visibility = Visibility.Visible;
    }

    void MatchList_Click(object sender, RoutedEventArgs e)
    {
        if (listedEncounters is int listed) EncountersBox.Value = listed;
    }

    void UpdateHonorHint()
    {
        int limit = (int)HonorBox.Maximum;
        HonorHint.Text = save == null ? "Arthur's honor, from worst to best."
            : originalHonor == null ? "Not found in this save."
            : $"From -{limit} (worst) to +{limit} (best) in this save. Step {Honor.Rank(HonorValue())} of 16 on the game's honor bar (9 = neutral).";
    }

    readonly Dictionary<NumberBox, TextBox> numberText = new();

    // NumberBox commits on blur or Enter. Read its text so Ctrl+S also sees the current edit.
    void TrackTyping(NumberBox box) => box.Loaded += (_, _) =>
    {
        if (numberText.ContainsKey(box) || FindChild<TextBox>(box) is not { } text) return;
        numberText[box] = text;
        text.TextChanged += (_, _) =>
        {
            if (loading) return;
            if (box == HonorBox) UpdateHonorHint();
            if (box == EncountersBox) UpdateEncountersHint();
            UpdateSaveButton();
        };
    };

    static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>The box's value including text typed but not committed yet; <paramref name="fallback"/> if there is none.</summary>
    double Typed(NumberBox box, double fallback)
    {
        if (numberText.TryGetValue(box, out var text) && box.NumberFormatter is INumberParser parser
            && parser.ParseDouble(text.Text) is double typed && !double.IsNaN(typed))
            return Math.Clamp(typed, box.Minimum, box.Maximum);
        return double.IsNaN(box.Value) ? fallback : box.Value;
    }

    long Cents() => (long)Math.Round(Typed(CashBox, originalCents / 100.0) * 100);
    int EncounterCount() => (int)Math.Round(Typed(EncountersBox, originalEncounters ?? 0));
    int HonorValue() => (int)Math.Round(Typed(HonorBox, originalHonor ?? 0));

    void Field_Changed(object sender, TextChangedEventArgs e)
    {
        if (!loading) UpdateSaveButton();
    }

    void Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (loading) return;
        if (double.IsNaN(args.NewValue))
        {
            sender.Value = double.IsNaN(args.OldValue) ? 0 : args.OldValue;
            return;
        }
        if (sender == HonorBox) UpdateHonorHint();
        if (sender == EncountersBox) UpdateEncountersHint();
        UpdateSaveButton();
    }

    List<string> PendingChanges()
    {
        var list = new List<string>();
        if (save == null) return list;
        if (TitleBox.Text != originalTitle) list.Add("name");
        if (Cents() != originalCents) list.Add("cash");
        if (originalEncounters != null && EncounterCount() != originalEncounters) list.Add("random encounters");
        if (originalHonor != null && HonorValue() != originalHonor) list.Add("honor");
        int missions = groups.Sum(g => g.Rows.Count(r => r.IsModified));
        if (missions > 0) list.Add(missions == 1 ? "1 mission" : $"{missions} missions");
        return list;
    }

    void UpdateSaveButton()
    {
        int n = PendingChanges().Count;
        SaveButton.IsEnabled = save != null && n > 0;
        SaveText.Text = n == 0 ? "Save" : $"Save ({n})";
    }

    async void Save_Click(object sender, RoutedEventArgs e) => await SaveChanges();

    async Task<bool> SaveChanges()
    {
        if (save == null || path == null || key == null) return false;
        var changes = PendingChanges();
        if (changes.Count == 0) return true;

        if (IsGameRunning())
        {
            var d = Ask("Red Dead Redemption 2 is running",
                "Close the game before saving. While it runs, the game can overwrite this save or keep using the old data.",
                "Save anyway", null, "Cancel");
            if (await d != ContentDialogResult.Primary) return false;
        }

        try
        {
            if (TitleBox.Text != originalTitle) save.Title = TitleBox.Text;
            long cents = Cents();
            int encounters = EncounterCount();
            int honor = HonorValue();
            if (cents != originalCents) Money.SetCents(save, cents);
            if (originalEncounters != null && encounters != originalEncounters) Stats.Set(save, Stats.UniqueEncounters, encounters);
            if (originalHonor != null && honor != originalHonor) Honor.Set(save, honor);
            foreach (var row in groups.SelectMany(group => group.Rows).Where(row => row.IsModified))
            {
                if (row.HasObjectives) Missions.SetObjectives(save, row.Entry, row.SelectedObjectives);
                else Missions.SetMedal(save, row.Entry, row.Medal);
            }

            var bak = save.Save(path, key);
            var saved = path;
            path = null;   // force a reload of the same file
            save = null;   // nothing pending any more, so selecting the slot again won't ask to discard
            FillSlots(saved);
            if (path == null) LoadSave(saved);
            ShowStatus(InfoBarSeverity.Success, "Saved",
                $"Changed {string.Join(", ", changes)}. A backup of the previous file was kept as {Path.GetFileName(bak)}.");
            return true;
        }
        catch (Exception ex)
        {
            // The in-memory save may be half-edited; read it again so what is shown matches the file.
            if (path != null) LoadSave(path);
            ShowStatus(InfoBarSeverity.Error, "Could not save", ex.Message);
            return false;
        }
    }

    static bool IsGameRunning()
    {
        var ps = Process.GetProcessesByName("RDR2");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (closeConfirmed || PendingChanges().Count == 0) return;
        args.Cancel = true;
        var choice = await Ask("Save changes?", $"You have unsaved changes: {string.Join(", ", PendingChanges())}.", "Save", "Don't save", "Cancel");
        if (choice == ContentDialogResult.Primary && !await SaveChanges()) return;
        if (choice == ContentDialogResult.None) return;
        closeConfirmed = true;
        Close();
    }

    async Task<bool> ConfirmDiscard()
    {
        var d = Ask("Discard changes?", $"You have unsaved changes: {string.Join(", ", PendingChanges())}.", "Discard", null, "Cancel");
        return await d == ContentDialogResult.Primary;
    }

    bool dialogOpen;

    /// <summary>Shows a dialog. WinUI allows only one at a time, so a second request (e.g. clicking X twice) is answered with None.</summary>
    async Task<ContentDialogResult> Ask(string title, string text, string primary, string? secondary, string close)
    {
        if (dialogOpen) return ContentDialogResult.None;
        dialogOpen = true;
        try { return await Dialog(title, text, primary, secondary, close).ShowAsync(); }
        finally { dialogOpen = false; }
    }

    ContentDialog Dialog(string title, string text, string primary, string? secondary, string close) => new()
    {
        XamlRoot = Root.XamlRoot,
        Title = title,
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
        PrimaryButtonText = primary,
        SecondaryButtonText = secondary ?? "",
        CloseButtonText = close,
        DefaultButton = ContentDialogButton.Primary,
    };
}
