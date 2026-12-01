using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Rdr2Save.Core;
using Windows.Globalization.NumberFormatting;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace Rdr2Save.App;

public sealed partial class MainWindow : Window
{
    const string OverviewTag = "overview";

    byte[]? key;
    string? path;
    SaveFile? save;
    List<MissionGroup> groups = new();
    readonly NavigationViewItem overviewItem;
    bool loading;
    bool revertingSlot;
    bool closeConfirmed;

    string originalTitle = "";
    long originalCents;
    int? originalEncounters, originalHonor;
    int? listedEncounters;
    int? goldRush;

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    public MainWindow(string? initialPath)
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        TitleIcon.Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "app256.png")));
        SizeAndCenter(1220, 860);
        AppWindow.Closing += OnClosing;

        CashBox.NumberFormatter = new DecimalFormatter
        {
            FractionDigits = 2, IntegerDigits = 1, IsGrouped = true,
            NumberRounder = new IncrementNumberRounder { Increment = 0.01, RoundingAlgorithm = RoundingAlgorithm.RoundHalfUp },
        };
        foreach (var box in new[] { EncountersBox, HonorBox })
            box.NumberFormatter = new DecimalFormatter
            {
                FractionDigits = 0, IntegerDigits = 1,
                NumberRounder = new IncrementNumberRounder { Increment = 1, RoundingAlgorithm = RoundingAlgorithm.RoundHalfUp },
            };
        foreach (var box in new[] { CashBox, EncountersBox, HonorBox }) TrackTyping(box);

        // Last resort for event handlers: report instead of closing the window and losing unsaved edits.
        Application.Current.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            ShowStatus(InfoBarSeverity.Error, "Something went wrong", e.Message);
        };

        overviewItem = new NavigationViewItem { Content = "Save", Tag = OverviewTag, Icon = new FontIcon { Glyph = "" } };
        Nav.MenuItems.Add(overviewItem);
        Nav.SelectedItem = overviewItem;

        key = KeyStore.TryLoad();
        SetEditable(false);
        Root.Loaded += (_, _) =>
        {
            FillSlots(initialPath);
            if (key == null) ShowMissingKey();
        };
    }

    void SizeAndCenter(int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int w = Math.Min((int)(width * scale), area.Width), h = Math.Min((int)(height * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(860 * scale);
            p.PreferredMinimumHeight = (int)(560 * scale);
        }
    }

    void ShowStatus(InfoBarSeverity severity, string title, string message, ButtonBase? action = null, bool progress = false)
    {
        Status.Severity = severity;
        Status.Title = title;
        Status.Message = message;
        Status.ActionButton = action;
        Status.Content = progress ? new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 12) } : null;
        Status.IsClosable = !progress;
        Status.IsOpen = true;
    }

    void ShowMissingKey()
    {
        var b = new Button { Content = "Find key…" };
        b.Click += async (_, _) => await FindKey();
        ShowStatus(InfoBarSeverity.Warning, "Save key needed",
            "The editor needs the game's save key once to read saves. Start RDR2 and load into Story Mode, then click Find key.", b);
    }

    void FillSlots(string? select)
    {
        string? missing = null;
        if (select != null && !File.Exists(select)) (missing, select) = (select, null);
        var items = new List<SlotItem>();
        foreach (var f in SaveSlots.Find())
            items.Add(new SlotItem(f, SafeTitle(f), $"Slot {Path.GetFileName(f)[^2..]} · {File.GetLastWriteTime(f):g}"));
        if (select != null && !items.Any(s => s.Path.Equals(select, StringComparison.OrdinalIgnoreCase)))
            items.Insert(0, new SlotItem(select, SafeTitle(select), $"{select} · {File.GetLastWriteTime(select):g}"));

        revertingSlot = true;
        SlotBox.ItemsSource = items;
        revertingSlot = false;
        var pick = items.FirstOrDefault(s => select != null && s.Path.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
        if (pick != null) SlotBox.SelectedItem = pick;
        else ShowStatus(InfoBarSeverity.Informational, "No saves found", $"Nothing in {SaveSlots.ProfilesRoot}. Use \"Open save file…\".");
        // After the selection, which loads a save and would otherwise close this message right away.
        if (missing != null) ShowStatus(InfoBarSeverity.Error, "File not found", missing);
    }

    static string SafeTitle(string file)
    {
        try
        {
            string title = SaveFile.PeekTitle(file);
            return string.IsNullOrWhiteSpace(title) ? Path.GetFileName(file) : title;
        }
        catch (Exception)
        {
            return $"{Path.GetFileName(file)} (unreadable)";
        }
    }

    async void SlotBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (revertingSlot || SlotBox.SelectedItem is not SlotItem s || s.Path == path) return;
        if (PendingChanges().Count > 0 && !await ConfirmDiscard())
        {
            revertingSlot = true;
            SlotBox.SelectedItem = (SlotBox.ItemsSource as List<SlotItem>)?.FirstOrDefault(i => i.Path == path);
            revertingSlot = false;
            return;
        }
        LoadSave(s.Path);
    }

    async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (path == null) return;
        if (PendingChanges().Count > 0 && !await ConfirmDiscard()) return;
        LoadSave(path);
        if (save == null || Status.IsOpen) return;
        ShowStatus(InfoBarSeverity.Informational, "Reloaded", "The save was read again from disk.");
    }

    void LoadSave(string file)
    {
        path = file;
        save = null;
        goldRush = null;
        listedEncounters = null;
        loading = true;
        try
        {
            // Keep the focused field enabled while reloading after Ctrl+S.
            groups = new();
            SaveHeader.Text = SafeTitle(file);
            SavePath.Text = file;
            if (key == null)
            {
                ClearFields();
                ShowMissingKey();
                return;
            }

            save = SaveFile.Load(file, key);
            originalTitle = save.Title;
            originalCents = Money.GetCents(save);
            originalEncounters = Stats.Get(save, Stats.UniqueEncounters);
            listedEncounters = Encounters.Read(save)?.Count(e => e.Done);
            goldRush = Achievements.Get(save, Achievements.GoldRush);
            originalHonor = Honor.Get(save);
            int honorLimit = Honor.Limit(save);

            SaveHeader.Text = originalTitle;
            TitleBox.Text = originalTitle;
            Show(CashBox, originalCents / 100.0);
            Show(EncountersBox, originalEncounters ?? 0);
            HonorBox.Minimum = -honorLimit;
            HonorBox.Maximum = honorLimit;
            Show(HonorBox, originalHonor ?? 0);

            groups = Missions.Read(save)
                .Select(m => new MissionRow(m, OnMissionChanged))
                .GroupBy(r => r.Entry.GroupOrder)
                .OrderBy(g => g.Key)
                .Select(g => new MissionGroup(g.Key, g))
                .ToList();
            SetEditable(true);
            EncountersBox.IsEnabled = originalEncounters != null;   // not every save has these
            HonorBox.IsEnabled = originalHonor != null;
            if (save.BadChecksums() is { Count: > 0 } bad)
                ShowStatus(InfoBarSeverity.Warning, "The game will call this save damaged",
                    $"Its checksums do not match its data ({string.Join(", ", bad)}). Saving any change here writes correct checksums; " +
                    "if the data itself is broken the game may still have problems with it.");
            else
                Status.IsOpen = false;
        }
        catch (Exception ex)
        {
            save = null;
            groups = new();
            ClearFields();
            SaveHeader.Text = Path.GetFileName(file);   // the header's title may be garbage too
            ShowStatus(InfoBarSeverity.Error, "Could not open this save", ex.Message);
        }
        finally
        {
            loading = false;
            BuildNavigation();
            UpdateTotals();
            UpdateSaveButton();
        }
    }

    /// <summary>Empties and disables the fields so nothing from a previously opened save stays on screen.</summary>
    void ClearFields()
    {
        TitleBox.Text = "";
        foreach (var box in new[] { CashBox, EncountersBox, HonorBox }) box.Value = double.NaN;
        SetEditable(false);
    }

    /// <summary>Sets a box through NaN so its text is rewritten even when the value is unchanged but other text was typed.</summary>
    static void Show(NumberBox box, double value)
    {
        box.Value = double.NaN;
        box.Value = value;
    }

    void SetEditable(bool on)
    {
        foreach (var c in new Control[] { TitleBox, CashBox, EncountersBox, HonorBox, AllGoldButton, ReloadButton }) c.IsEnabled = on;
        if (!on) SaveButton.IsEnabled = false;
        UpdateHonorHint();
        UpdateEncountersHint();
    }

    async Task OpenFile()
    {
        if (PendingChanges().Count > 0 && !await ConfirmDiscard()) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file != null) FillSlots(file.Path);
    }

    async Task FindKey()
    {
        var savePath = path ?? (SlotBox.SelectedItem as SlotItem)?.Path;
        if (savePath == null)
        {
            await Ask("Find save key", "Select a save first; the key is checked against it.", "OK", null, "Close");
            return;
        }
        var d = Ask("Find save key",
            "The editor needs the game's save key once; it is then stored on this PC.\n\n" +
            "Scan the running game: start RDR2 and load into Story Mode first (fastest, most reliable).\n" +
            "Scan RDR2.exe: pick the game's executable file.",
            "Scan running game", "Scan RDR2.exe…", "Cancel");
        var choice = await d;
        if (choice == ContentDialogResult.None) return;

        string? exe = null;
        if (choice == ContentDialogResult.Secondary)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            exe = file.Path;
        }

        FindKeyItem.IsEnabled = false;
        ShowStatus(InfoBarSeverity.Informational, "Looking for the key…", "This can take a few minutes.", progress: true);
        try
        {
            var found = await Task.Run(() =>
            {
                var target = KeyFinder.FindZeroBlockCiphertext(File.ReadAllBytes(savePath));
                var k = exe == null ? KeyFinder.ScanProcess("RDR2", target) : KeyFinder.ScanFile(exe, target);
                if (k != null) SaveFile.Load(savePath, k);   // throws if it does not decrypt this save
                return k;
            });
            if (found == null)
            {
                ShowStatus(InfoBarSeverity.Warning, "Key not found",
                    exe == null ? "Is RDR2 running and loaded into Story Mode?" : "Try scanning the running game instead.");
                return;
            }
            key = found;
            var stored = KeyStore.Store(found);
            path = null;
            LoadSave(savePath);
            ShowStatus(InfoBarSeverity.Success, "Key found", $"Stored in {stored}. You won't need to do this again.");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Key search failed", ex.Message);
        }
        finally
        {
            FindKeyItem.IsEnabled = true;
        }
    }
}
