using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Rdr2Save.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Globalization.NumberFormatting;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Rdr2Save.App;

public sealed partial class MainWindow : Window
{
    const string OverviewTag = "overview";

    // Kept in memory only, like everything here: the editor stores nothing on the PC.
    byte[]? key;
    bool readingKey;
    string? extraFolder;   // a save folder the user chose for this session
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

        SetEditable(false);
        Root.Loaded += (_, _) => FillSlots(initialPath);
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
            "The editor reads the save key from the installed game, but could not get it on this PC. " +
            "Start RDR2 and load into Story Mode, then click Find key.", b);
    }

    /// <summary>Reads the key from the installed game (about a second), then loads the current save. Kept in memory only.</summary>
    async Task LoadWithGameKey(string file)
    {
        if (readingKey) return;
        readingKey = true;
        ShowStatus(InfoBarSeverity.Informational, "Reading the save key from the game…", "This usually takes a second, longer the first time after a restart.", progress: true);
        try
        {
            key = await Task.Run(() => SaveKey.TryFind(file));
        }
        catch (Exception)
        {
            key = null;
        }
        finally
        {
            readingKey = false;
        }
        if (key == null) ShowMissingKey();
        else if (path != null) LoadSave(path);   // the slot the user is on now, which may have changed meanwhile
    }

    void FillSlots(string? select)
    {
        string? missing = null;
        if (select != null && !File.Exists(select)) (missing, select) = (select, null);
        var items = new List<SlotItem>();
        var files = SaveSlots.Find()
            .Concat(extraFolder == null ? [] : SaveSlots.FindIn(extraFolder))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            // Slots from a chosen folder also show where they are, so two "slot 00" files can be told apart.
            string where = f.StartsWith(SaveSlots.ProfilesRoot, StringComparison.OrdinalIgnoreCase) ? "" : $" · {Path.GetDirectoryName(f)}";
            items.Add(new SlotItem(f, SafeTitle(f), $"Slot {Path.GetFileName(f)[^2..]} · {File.GetLastWriteTime(f):g}{where}"));
        }
        if (select != null && !items.Any(s => s.Path.Equals(select, StringComparison.OrdinalIgnoreCase)))
            items.Insert(0, new SlotItem(select, SafeTitle(select), $"{select} · {File.GetLastWriteTime(select):g}"));

        revertingSlot = true;
        SlotBox.ItemsSource = items;
        revertingSlot = false;
        var pick = items.FirstOrDefault(s => select != null && s.Path.Equals(select, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
        if (pick != null) SlotBox.SelectedItem = pick;
        else
        {
            var choose = new Button { Content = "Choose folder…" };
            choose.Click += async (_, _) => await ChooseFolder();
            ShowStatus(InfoBarSeverity.Informational, "No saves found",
                $"Nothing in {SaveSlots.ProfilesRoot}. If your game keeps its saves somewhere else, choose that folder, " +
                "or drag a save file onto this window.", choose);
        }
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
            // The fields are not cleared first, so the focused one stays enabled while reloading after Ctrl+S.
            groups = new();
            SaveHeader.Text = SafeTitle(file);
            SavePath.Text = file;
            if (key == null)
            {
                ClearFields();
                _ = LoadWithGameKey(file);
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

    async void ChooseFolder_Click(object sender, RoutedEventArgs e) => await ChooseFolder();

    /// <summary>
    /// For games that keep saves outside Documents. The folder dialog is the only thing that leaves a record: Windows
    /// writes the folder and the program name to ComDlg32\LastVisitedPidlMRU. So the user is told and asked first.
    /// </summary>
    async Task ChooseFolder()
    {
        // Unsaved changes are confirmed by the slot list itself when the new slot gets selected.
        var answer = await Ask("Choose a save folder",
            "Windows remembers folders picked in its folder dialog: it writes the folder and this program's name to your registry, " +
            "in its list of recently used folders. The editor itself stores nothing and forgets the folder when you close it.\n\n" +
            "To leave no record, drag a save file onto this window instead.",
            "Choose folder…", null, "Cancel");
        if (answer != ContentDialogResult.Primary) return;

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        var slots = await Task.Run(() => SaveSlots.FindIn(folder.Path));
        if (slots.Count == 0)
        {
            ShowStatus(InfoBarSeverity.Warning, "No saves in this folder", $"No SRDR3xxxx save files in {folder.Path} or the folders inside it.");
            return;
        }
        extraFolder = folder.Path;
        FillSlots(slots[0]);
    }

    void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Open save";
    }

    async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        IReadOnlyList<IStorageItem> items;
        var deferral = e.GetDeferral();
        try { items = await e.DataView.GetStorageItemsAsync(); }
        finally { deferral.Complete(); }
        if (items.OfType<StorageFile>().FirstOrDefault() is not { } file) return;
        FillSlots(file.Path);   // selecting it asks about unsaved changes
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
            "The editor normally reads the save key from the installed game when it opens a save, and keeps it only while it is open. " +
            "Nothing is stored on this PC.\n\n" +
            "If the game was not found, start RDR2, load into Story Mode, and scan the running game.",
            "Scan running game", null, "Cancel");
        if (await d != ContentDialogResult.Primary) return;

        FindKeyItem.IsEnabled = false;
        ShowStatus(InfoBarSeverity.Informational, "Looking for the key…", "This can take a few minutes.", progress: true);
        try
        {
            var found = await Task.Run(() =>
            {
                var target = KeyFinder.FindZeroBlockCiphertext(File.ReadAllBytes(savePath));
                var k = KeyFinder.ScanProcess("RDR2", target);
                if (k != null) SaveFile.Load(savePath, k);   // throws if it does not decrypt this save
                return k;
            });
            if (found == null)
            {
                ShowStatus(InfoBarSeverity.Warning, "Key not found", "Is RDR2 running and loaded into Story Mode?");
                return;
            }
            key = found;
            path = null;
            LoadSave(savePath);
            ShowStatus(InfoBarSeverity.Success, "Key found", "The editor keeps it only until you close it.");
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
