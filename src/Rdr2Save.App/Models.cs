using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rdr2Save.Core;

namespace Rdr2Save.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record SlotItem(string Path, string Title, string Detail);

static class MedalStyle
{
    public static readonly SolidColorBrush Gold = new(ColorHelper.FromArgb(255, 212, 167, 44));
    public static readonly SolidColorBrush Silver = new(ColorHelper.FromArgb(255, 150, 160, 172));
    public static readonly SolidColorBrush Bronze = new(ColorHelper.FromArgb(255, 176, 108, 58));
    public static readonly SolidColorBrush None = new(ColorHelper.FromArgb(255, 110, 118, 128));

    public static SolidColorBrush Brush(Medal m) => m switch
    {
        Medal.Gold => Gold,
        Medal.Silver => Silver,
        Medal.Bronze => Bronze,
        _ => None,
    };
}

/// <summary>One completed mission. The medal is edited here and only written to the save on Save.</summary>
public sealed class MissionRow : Observable
{
    readonly Action changed;
    Medal medal;

    public MissionRow(MissionEntry entry, Action changed)
    {
        Entry = entry;
        medal = entry.Medal;
        this.changed = changed;
    }

    public MissionEntry Entry { get; }
    public string Title => Entry.Title;
    public bool HasMedal => Entry.HasMedal;

    public string Detail => $"#{Entry.Index + 1} · {Entry.Code} · " + (Entry.Info?.Kind switch
    {
        MissionKind.Story => "Story mission",
        MissionKind.Side => "Side mission",
        MissionKind.Stranger => "Stranger mission",
        MissionKind.Bounty => "Bounty",
        MissionKind.CampRequest => "Camp item request",
        MissionKind.Other => "Not shown in the game's menus",
        _ => "Unknown",
    });

    public Visibility PickerVisibility => HasMedal ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoMedalVisibility => HasMedal ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>For entries without a medal. The scripts write 0 to undo a Special Edition job; 1 was never seen.</summary>
    public string StatusText => Entry.Medal switch { Medal.Value0 => "Not completed", Medal.Value1 => "State 1 (unknown)", _ => "Completed, no medal" };

    public Medal Medal
    {
        get => medal;
        set
        {
            if (medal == value || !HasMedal) return;
            medal = value;
            Raise();
            Raise(nameof(MedalIndex));
            Raise(nameof(MedalBrush));
            Raise(nameof(IsModified));
            Raise(nameof(ModifiedVisibility));
            changed();
        }
    }

    /// <summary>ComboBox index: 0 gold, 1 silver, 2 bronze.</summary>
    public int MedalIndex
    {
        get => medal switch { Medal.Gold => 0, Medal.Silver => 1, Medal.Bronze => 2, _ => -1 };
        set
        {
            if (value >= 0)
                Medal = value switch { 0 => Medal.Gold, 1 => Medal.Silver, _ => Medal.Bronze };
        }
    }

    public bool IsModified => medal != Entry.Medal;
    public Visibility ModifiedVisibility => IsModified ? Visibility.Visible : Visibility.Collapsed;
    public Brush MedalBrush => MedalStyle.Brush(medal);
    public string MedalGlyph => HasMedal ? "" : "";
}

/// <summary>A chapter, or Strangers / Bounty Hunting / Camp Item Requests / Other, and the completed entries in it.</summary>
public sealed class MissionGroup : Observable
{
    public MissionGroup(int order, IEnumerable<MissionRow> rows)
    {
        Order = order;
        Name = MissionCatalog.GroupName(order);
        Rows = rows.ToList();
    }

    public int Order { get; }
    public string Name { get; }
    public List<MissionRow> Rows { get; }
    public string Glyph => Order switch { <= 8 => "", 10 => "", 11 => "", 12 => "\uE7B8", _ => "" };

    string Noun => Order == 12 ? "request" : "mission";
    public string CountText => Rows.Count == 1 ? $"1 {Noun}" : $"{Rows.Count} {Noun}s";
    public string GoldText => Rows.Count(r => r.Medal == Medal.Gold).ToString();
    public string SilverText => Rows.Count(r => r.Medal == Medal.Silver).ToString();
    public string BronzeText => Rows.Count(r => r.Medal == Medal.Bronze).ToString();
    public string NoMedalText => Rows.Count(r => !r.HasMedal).ToString();

    public string Summary
    {
        get
        {
            var parts = new List<string> { CountText };
            if (Rows.Any(r => r.HasMedal)) parts.Add($"{GoldText} gold, {SilverText} silver, {BronzeText} bronze");
            if (Rows.Any(r => !r.HasMedal)) parts.Add($"{NoMedalText} without medal");
            return string.Join(" · ", parts);
        }
    }

    public string Note => Order switch
    {
        10 => "Stranger missions. The game lists these outside the chapter lists.",
        11 => "Bounties are completed without a medal, so there is nothing to grade.",
        12 => "Things gang members asked you to bring to camp. The game logs each finished request like a mission, without a medal.",
        13 => "Entries the game keeps without a title. They do not appear in the game's menus and cannot be graded.",
        _ => "Missions you completed in this chapter, in the order you finished them. The game's menu shows only the latest part of a series.",
    };

    public void Refresh()
    {
        Raise(nameof(GoldText));
        Raise(nameof(SilverText));
        Raise(nameof(BronzeText));
        Raise(nameof(Summary));
    }
}
