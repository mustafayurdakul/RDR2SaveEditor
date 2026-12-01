using Rdr2Save.Core;

namespace Rdr2Save.Tests;

/// <summary>Read-only checks over every real save on this PC.</summary>
public class CorpusTests
{
    [Fact]
    public void Corpus_HasSaves_AndTheKeyComesFromTheInstalledGame()
    {
        Assert.True(Corpus.Files.Count >= 10, $"only {Corpus.Files.Count} saves found");
        Assert.NotNull(SaveKey.FindGameExe());
        Assert.Equal(32, Corpus.Key.Length);
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void Roundtrip_IsByteIdentical(string file)
    {
        // Serialize recomputes every CHKS and the header checksum, so this also proves they all match.
        var raw = File.ReadAllBytes(file);
        Assert.Equal(raw, SaveFile.Load(file, Corpus.Key).Serialize(Corpus.Key));
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void EveryValue_IsReadableAndConsistent(string file)
    {
        var s = SaveFile.Load(file, Corpus.Key);

        Assert.Equal(10, s.Sections.Count);
        Assert.All(s.Sections, sec => Assert.True(sec.ChksOffset >= 0, $"{sec.Name} has no CHKS"));
        Assert.False(string.IsNullOrWhiteSpace(s.Title));

        Assert.InRange(Money.GetCents(s), 0, Money.MaxCents);
        Assert.NotNull(Stats.Get(s, Stats.UniqueEncounters));

        var honor = Honor.Get(s);
        Assert.NotNull(honor);
        Assert.Equal(Stats.Get(s, Honor.Stat), honor);                 // the global and its mirror stat agree
        Assert.InRange(honor!.Value, -Honor.Limit(s), Honor.Limit(s));

        var missions = Missions.Read(s);
        Assert.NotEmpty(missions);
        Assert.All(missions, m => Assert.True(m.Info != null, $"unknown mission {m.Hash:X8}"));
        Assert.All(missions, m => Assert.Contains(m.Medal, new[] { Medal.NoMedal, Medal.Bronze, Medal.Silver, Medal.Gold }));
        Assert.Equal(missions.Count, missions.Select(m => m.Offset).Distinct().Count());
    }

    [Fact]
    public void FullSave_FromAnotherPlayer()
    {
        var s = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        // Edited wallet, untouched stat: reading must not fail.
        Assert.Equal(99_999_999_050, Money.GetCents(s));
        Assert.Equal(109_711_176, Money.GetStatCents(s));
        // Epilogue save: feature bit 6 is set, so the game allows ±320, and this player is at the top.
        Assert.Equal(320, Honor.Limit(s));
        Assert.Equal(320, Honor.Get(s));
        Assert.Equal(16, Honor.Rank(320));
        // A second playthrough confirms the encounter list: 95 kinds done == the counter.
        Assert.Equal(95, Encounters.Read(s)!.Count(e => e.Done));
        Assert.Equal(95, Stats.Get(s, Stats.UniqueEncounters));
        // Every one of its 228 entries is known, across all chapters, both epilogues and the extra groups.
        var ms = Missions.Read(s);
        Assert.Equal(228, ms.Count);
        Assert.All(ms, m => Assert.NotNull(m.Info));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13 }, ms.Select(m => m.GroupOrder).Distinct().OrderBy(g => g));
    }

    [Fact]
    public void StaleChecksum_IsDetected()
    {
        // One body byte flipped without fixing CHKS; the game called this save damaged.
        Assert.True(File.Exists(Corpus.Stale));
        var raw = File.ReadAllBytes(Corpus.Stale);
        var s = SaveFile.Load(Corpus.Stale, Corpus.Key);
        Assert.Equal(new[] { "S008" }, s.BadChecksums());
        Assert.NotEqual(raw, s.Serialize(Corpus.Key));
        Assert.Empty(s.BadChecksums());                               // Serialize fixed them
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void EncounterList_IsReadable(string file)
    {
        var list = Encounters.Read(SaveFile.Load(file, Corpus.Key));
        Assert.NotNull(list);
        Assert.Equal(Encounters.KnownTypes, list!.Count);                // no completions in unnamed slots
        Assert.Equal(list.Count, list.Select(e => e.Index).Distinct().Count());
        Assert.All(list, e => Assert.InRange(e.TimesCompleted, 0, 10_000));
        Assert.Contains(list, e => e.Done);
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void Inventory_IsReadable(string file)
    {
        var s = SaveFile.Load(file, Corpus.Key);
        var all = Inventory.Read(s);
        Assert.True(all.Count > 50);
        Assert.Equal(all.Count, all.Select(i => i.Id).Distinct().Count());           // ids are unique
        var cash = Assert.Single(all, i => i.Hash == Inventory.CashItem);
        Assert.Equal(Money.GetCents(s), cash.Quantity);

        var stacks = Inventory.Stacks(s);
        Assert.Contains(stacks, i => i.Slot == Inventory.Satchel && i.Kind == ItemKind.Consumable);
        Assert.All(stacks, i => Assert.InRange(i.Quantity, 1, 100_000));
        // Nearly every stack has a known name and the game's display name.
        Assert.True(stacks.Count(i => i.Info?.Text != null) >= stacks.Count * 9 / 10);
    }

    [Fact]
    public void CountersAndCopies_Match_InUneditedSaves()
    {
        // profile-backups was copied before any editor touched these saves.
        Assert.True(Corpus.Unedited.Count >= 10);
        foreach (var f in Corpus.Unedited)
        {
            var s = SaveFile.Load(f, Corpus.Key);
            Assert.Equal(Stats.Get(s, Stats.UniqueEncounters), Encounters.Read(s)!.Count(e => e.Done));
            Assert.Equal(Money.GetCents(s), Money.GetStatCents(s));   // the game keeps both cash copies in step
        }
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void BadChecksums_IsEmptyForGoodSaves(string file) =>
        Assert.Empty(SaveFile.Load(file, Corpus.Key).BadChecksums());

    [Fact]
    public void SaveSlots_ListsOnlyMainSlotFiles()
    {
        var slots = SaveSlots.Find();
        Assert.NotEmpty(slots);
        Assert.All(slots, f => Assert.Matches(@"^SRDR3\d{4}$", Path.GetFileName(f)));
        Assert.Equal(slots.OrderByDescending(File.GetLastWriteTimeUtc), slots);
    }
}
