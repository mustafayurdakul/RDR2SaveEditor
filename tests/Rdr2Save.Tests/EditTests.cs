using System.Buffers.Binary;
using Rdr2Save.Core;

namespace Rdr2Save.Tests;

/// <summary>Edits on a temp copy of the newest slot: each edit must change exactly the bytes it is meant to.</summary>
public sealed class EditTests : IDisposable
{
    readonly string dir, path;
    readonly byte[] original;

    public EditTests()
    {
        path = Corpus.TempCopy(out dir);
        original = File.ReadAllBytes(path);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    SaveFile Load() => SaveFile.Load(path, Corpus.Key);

    SaveFile Reload(SaveFile s)
    {
        var p = Path.Combine(dir, $"edited-{Guid.NewGuid():N}");
        File.WriteAllBytes(p, s.Serialize(Corpus.Key));
        return SaveFile.Load(p, Corpus.Key);
    }

    /// <summary>Changed 4-byte words in the decrypted body, by section, not counting the CHKS fields.</summary>
    static List<string> ChangedWords(SaveFile a, SaveFile b)
    {
        Assert.Equal(a.Body.Length, b.Body.Length);
        var secs = a.Sections;
        var list = new List<string>();
        for (int o = 0; o < a.Body.Length; o += 4)
        {
            if (a.Body.AsSpan(o, 4).SequenceEqual(b.Body.AsSpan(o, 4))) continue;
            var sec = secs.Where(x => x.Offset <= o).MaxBy(x => x.Offset);
            if (sec != null && o >= sec.ChksOffset + 8 && o < sec.ChksOffset + 16) continue;
            list.Add(sec?.Name ?? "TABLE");
        }
        return list;
    }

    const uint ChecklistStruct = 0x20F87B1F;

    static int ChecklistRecord(SaveFile s, uint mission) =>
        new Pso(s.Body, s.Sections[0]).Instances(ChecklistStruct)
            .Single(offset => BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(offset + 8)) == mission);

    /// <summary>
    /// The mission's stored objective IDs as hex, decoded here independently of the editor, the way the game
    /// writes them: a 64-bit pointer (block id in the low 20 bits, byte offset above, second word little-endian),
    /// then count and capacity, which are equal. An empty list is 12 zero bytes.
    /// </summary>
    static string StoredGoals(SaveFile s, uint mission)
    {
        var descriptor = s.Body.AsSpan(ChecklistRecord(s, mission) + 16, 12);
        int count = BinaryPrimitives.ReadUInt16BigEndian(descriptor[8..]);
        if (count == 0)
        {
            Assert.Equal(new byte[12], descriptor.ToArray());
            return "";
        }
        Assert.Equal(count, BinaryPrimitives.ReadUInt16BigEndian(descriptor[10..]));
        ulong pointer = BinaryPrimitives.ReadUInt32BigEndian(descriptor) | (ulong)BinaryPrimitives.ReadUInt32LittleEndian(descriptor[4..]) << 32;
        var block = new Pso(s.Body, s.Sections[0]).Blocks[(int)(pointer & 0xFFFFF) - 1];
        Assert.Equal(6u, block.StructHash);
        Assert.True((long)(pointer >> 20) + count * 4 <= block.Length);
        return Convert.ToHexString(s.Body, block.Offset + (int)(pointer >> 20), count * 4);
    }

    [Fact]
    public void Title_ChangesHeaderOnly()
    {
        var before = Load();
        var s = Load();
        s.Title = "Editor test ünicode ✓";
        var after = Reload(s);
        Assert.Equal("Editor test ünicode ✓", after.Title);
        Assert.Empty(ChangedWords(before, after));
        Assert.Equal(before.Timestamp, after.Timestamp);
    }

    [Fact]
    public void Title_OfMaxLength_Fits_AndLongerIsRejected()
    {
        var s = Load();
        var max = new string('x', 127);
        s.Title = max;
        Assert.Equal(max, Reload(s).Title);
        Assert.Throws<ArgumentException>(() => s.Title = new string('x', 128));
    }

    [Fact]
    public void Cash_WritesBothCopiesInCode()
    {
        var before = Load();
        var s = Load();
        long cents = Money.GetCents(s) + 123_456;
        Money.SetCents(s, cents);
        var after = Reload(s);
        Assert.Equal(cents, Money.GetCents(after));
        var changed = ChangedWords(before, after);
        Assert.InRange(changed.Count, 2, 3);                  // s64 stat (1-2 words) + s32 map entry
        Assert.All(changed, n => Assert.Equal("CODE", n));
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(Money.MaxCents + 1)]
    public void Cash_OutOfRange_IsRejected(long cents) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Money.SetCents(Load(), cents));

    [Theory]
    [InlineData(2_147_483_647L)]          // largest the s32 stat holds
    [InlineData(5_000_000_000L)]          // above it: the wallet keeps it, the stat is clamped
    [InlineData(Money.MaxCents)]
    public void Cash_Large_RoundTrips(long cents)
    {
        var after = Reload(Set(cents));
        Assert.Equal(cents, Money.GetCents(after));
        Assert.Equal(Math.Min(cents, int.MaxValue), Money.GetStatCents(after));

        SaveFile Set(long c) { var s = Load(); Money.SetCents(s, c); return s; }
    }

    [Fact]
    public void Encounters_ChangesOneWord()
    {
        var before = Load();
        var s = Load();
        int n = (Stats.Get(s, Stats.UniqueEncounters) ?? 0) + 7;
        Stats.Set(s, Stats.UniqueEncounters, n);
        var after = Reload(s);
        Assert.Equal(n, Stats.Get(after, Stats.UniqueEncounters));
        Assert.Equal(new[] { "CODE" }, ChangedWords(before, after));
        Assert.Equal(Encounters.Read(before), Encounters.Read(after));   // the counter does not touch the list
    }

    [Fact]
    public void ItemCount_ChangesOnlyThatStack()
    {
        var before = Load();
        var s = Load();
        var tonic = Inventory.Stacks(s).First(i => i.Kind == ItemKind.Consumable);
        long n = tonic.Quantity == 99 ? 98 : 99;
        Inventory.SetQuantity(s, tonic, n);
        var after = Reload(s);
        Assert.Equal(new[] { "CODE" }, ChangedWords(before, after));             // the low word of the s64 count
        Assert.Equal(n, Inventory.Stacks(after).Single(i => i.Id == tonic.Id).Quantity);
        Assert.Equal(Money.GetCents(before), Money.GetCents(after));
    }

    [Fact]
    public void ItemCount_Rules()
    {
        var s = Load();
        var stacks = Inventory.Stacks(s);
        var doc = stacks.First(i => i.Kind == ItemKind.Document);
        Assert.Throws<InvalidOperationException>(() => Inventory.SetQuantity(s, doc, 5));
        var ammo = stacks.First(i => i.Kind == ItemKind.Ammo);
        Assert.Throws<ArgumentOutOfRangeException>(() => Inventory.SetQuantity(s, ammo, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Inventory.SetQuantity(s, ammo, Inventory.MaxCount + 1));
        Inventory.SetQuantity(s, ammo, Inventory.MaxCount);
        Assert.Throws<InvalidOperationException>(() => Inventory.SetQuantity(s, ammo, 7));   // stale entry
        Assert.Equal(Inventory.MaxCount, Inventory.Stacks(Reload(s)).Single(i => i.Id == ammo.Id).Quantity);
    }

    [Fact]
    public void Stats_UnknownStat_IsRejected() =>
        Assert.Throws<InvalidDataException>(() => Stats.Set(Load(), Hashing.Joaat("NO_SUCH_STAT_XYZ"), 1));

    [Fact]
    public void Honor_ChangesGlobalAndStat()
    {
        var before = Load();
        var s = Load();
        Assert.Equal(Stats.Get(s, Honor.Stat), Honor.Get(s));   // found the real global, not some other word
        int value = Honor.Get(s) == -100 ? -120 : -100;
        Honor.Set(s, value);
        var after = Reload(s);
        Assert.Equal(value, Honor.Get(after));
        Assert.Equal(value, Stats.Get(after, Honor.Stat));
        // honor + its stat, plus the "lowest level reached" field when -100 is a new low (level 2)
        bool newLow = Honor.Level(value) > Honor.LevelsReached(before)!.Value.Bad;
        Assert.Equal(newLow ? new[] { "CODE", "S000", "S000" } : new[] { "CODE", "S000" }, ChangedWords(before, after).OrderBy(x => x));
        Assert.Equal(Honor.Limit(before), Honor.Limit(after));
    }

    [Fact]
    public void Honor_Limits_AreEnforced()
    {
        var s = Load();
        int limit = Honor.Limit(s);
        Assert.Contains(limit, new[] { 240, 320 });
        Honor.Set(s, limit);
        Honor.Set(s, -limit);
        Assert.Equal(-limit, Honor.Get(Reload(s)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Honor.Set(s, limit + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Honor.Set(s, -limit - 1));
    }

    [Fact]
    public void Medals_AllGold_ChangesOnlyGradedMissionsAndGoldRush()
    {
        var before = Load();
        var s = Load();
        var graded = Missions.Read(s).Count(m => m.NeedsGold);
        Assert.Equal(graded, Missions.SetAllGold(s));
        var after = Reload(s);
        foreach (var section in before.Sections.Skip(1))
        {
            var updated = after.Sections.Single(sec => sec.Name == section.Name);
            Assert.True(before.Body.AsSpan(section.PsoOffset, section.PsoSize)
                .SequenceEqual(after.Body.AsSpan(updated.PsoOffset, updated.PsoSize)));
        }
        var b = Missions.Read(before);
        var a = Missions.Read(after);
        Assert.Equal(b.Select(m => m.Hash), a.Select(m => m.Hash));
        for (int i = 0; i < a.Count; i++)
            Assert.Equal(b[i].HasMedal ? Medal.Gold : b[i].Medal, a[i].Medal);
        Assert.Equal(0, Missions.SetAllGold(after));
    }

    [Fact]
    public void ExistingGold_RepairsTheFirstShallBeLast_WithoutAdvancingGoldRush()
    {
        var save = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        var mission = Missions.Read(save).Single(m => m.Code == "SEN1");
        Assert.Equal(Medal.Gold, mission.Medal);
        int? progress = Achievements.Get(save, Achievements.GoldRush);
        Missions.SetMedal(save, mission, Medal.Gold);

        int record = ChecklistRecord(save, mission.Hash);
        // Reproduce a gold save with just the first objective checked.
        save.Body[record + 25] = 1;
        save.Body[record + 27] = 1;
        var partial = Reload(save);
        mission = Missions.Read(partial).Single(m => m.Code == "SEN1");
        Assert.True(mission.NeedsGoldObjectives);
        Missions.SetMedal(partial, mission, Medal.Gold);
        var repaired = Reload(partial);
        Assert.Equal("F14985B75C46320E7F45295A3DFE3A8A", StoredGoals(repaired, mission.Hash));
        Assert.Equal(progress, Achievements.Get(repaired, Achievements.GoldRush));
        Assert.Empty(repaired.BadChecksums());
        var bytes = repaired.Serialize(Corpus.Key);
        Missions.SetMedal(repaired, Missions.Read(repaired).Single(m => m.Code == "SEN1"), Medal.Gold);
        Assert.Equal(bytes, repaired.Serialize(Corpus.Key));
    }

    [Fact]
    public void IndividualObjectives_RoundTripExactChoicesAndRegrade()
    {
        var save = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        MissionEntry Sean() => Missions.Read(save).Single(m => m.Code == "SEN1");
        var original = Sean();
        Assert.Equal(4, original.Objectives.Count);
        var otherGoals = Missions.Read(save).Where(m => m.Code != "SEN1").SelectMany(m => m.Objectives).ToArray();
        int? progress = Achievements.Get(save, Achievements.GoldRush);
        uint stealth = Hashing.Joaat("SEN1_STEALTHKILL"), rope = Hashing.Joaat("SEN1_SHOOTROPE");
        const uint headshots = 0x7F45295A, health = 0x3DFE3A8A;

        void Check(Medal expected, params uint[] selected)
        {
            Missions.SetObjectives(save, Sean(), selected);
            save = Reload(save);
            var mission = Sean();
            Assert.Equal(expected, mission.Medal);
            Assert.Equal(selected.Order(), mission.Objectives.Where(goal => goal.Completed).Select(goal => goal.Id).Order());
            Assert.Empty(save.BadChecksums());
        }

        Check(Medal.Bronze);
        Check(Medal.Bronze, rope);
        Check(Medal.Silver, rope, health);
        var previousSilver = Sean();
        Check(Medal.Silver, stealth, headshots);
        Assert.Throws<InvalidOperationException>(() => Missions.SetObjectives(save, previousSilver, [rope, headshots]));
        Assert.Throws<ArgumentException>(() => Missions.SetObjectives(save, Sean(), [rope, rope]));
        Assert.Throws<ArgumentException>(() => Missions.SetObjectives(save, Sean(), [0xFFFFFFFF]));
        Check(Medal.Silver, stealth, rope, health);
        Check(Medal.Gold, stealth, rope, headshots, health);
        Check(Medal.Silver, rope, health);
        var bytes = save.Serialize(Corpus.Key);
        Check(Medal.Silver, health, rope);
        Assert.Equal(bytes, save.Serialize(Corpus.Key));
        Assert.Equal(progress, Achievements.Get(save, Achievements.GoldRush));
        Assert.Equal(otherGoals, Missions.Read(save).Where(m => m.Code != "SEN1").SelectMany(m => m.Objectives));
    }

    [Fact]
    public void ObjectiveLists_GoInTheGamesHashBlock_AndReuseTheirRoom()
    {
        var untouched = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        var save = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        var before = new Pso(save.Body, save.Sections[0]).Blocks;
        int hash = before.ToList().FindIndex(b => b.StructHash == 6);
        Assert.Equal(1, before.Count(b => b.StructHash == 6));
        // This hash block is 0x3280 bytes, so new lists land past 4 KB and need the pointer's second word.
        Assert.Equal(0x3280, before[hash].Length);
        var sean = Missions.Read(save).Single(m => m.Code == "SEN1");
        uint stealth = Hashing.Joaat("SEN1_STEALTHKILL"), rope = Hashing.Joaat("SEN1_SHOOTROPE");
        const uint headshots = 0x7F45295A, health = 0x3DFE3A8A;
        int HashLength() => new Pso(save.Body, save.Sections[0]).Blocks[hash].Length;

        void Set(params uint[] goals)
        {
            Missions.SetObjectives(save, Missions.Read(save)[sean.Index], goals);
            save = Reload(save);
            Assert.Equal(string.Concat(sean.Objectives.Where(goal => goals.Contains(goal.Id)).Select(goal => $"{goal.Id:X8}")),
                StoredGoals(save, sean.Hash));
            Assert.Empty(save.BadChecksums());

            // Laid out like a game save: the same blocks in the same order, one hash block, 16-byte alignment,
            // 'p' padding, and every later block moved by the same amount.
            var blocks = new Pso(save.Body, save.Sections[0]).Blocks;
            Assert.Equal(before.Select(b => b.StructHash), blocks.Select(b => b.StructHash));
            int shift = blocks[hash + 1].Offset - before[hash + 1].Offset;
            for (int i = 0; i < blocks.Count; i++)
            {
                Assert.Equal(before[i].Offset + (i > hash ? shift : 0), blocks[i].Offset);
                if (i != hash) Assert.Equal(before[i].Length, blocks[i].Length);
            }
            int psin = save.Sections[0].PsoOffset, end = blocks[hash].Offset + blocks[hash].Length;
            Assert.Equal((end - psin + 15) & ~15, blocks[hash + 1].Offset - psin);
            Assert.All(save.Body[end..blocks[hash + 1].Offset], b => Assert.Equal((byte)'p', b));
        }

        Set(rope, health);
        Assert.Equal(0x3288, HashLength());
        Assert.Equal("2800000A03000000", Convert.ToHexString(save.Body, ChecklistRecord(save, sean.Hash) + 16, 8));

        // That list now ends the block, so further edits of this mission rewrite it in place.
        Set(stealth, rope, health);
        Set(rope);
        Set(stealth, rope, headshots, health);
        Assert.Equal(0x3290, HashLength());
        Set();
        Assert.Equal(0x3280, HashLength());
        // SEN1 starts with an empty list in this save, so the body is back to the original except the medal word.
        Assert.Equal(untouched.Body.Length, save.Body.Length);
        Assert.Equal(new[] { "CODE" }, ChangedWords(untouched, save));
    }

    [Theory]
    [InlineData("unknown objective")]
    [InlineData("missing block")]
    [InlineData("past the block")]
    public void UnreadableChecklist_IsLeftAlone_AndMedalsStillChange(string damage)
    {
        var save = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        var sean = Missions.Read(save).Single(m => m.Code == "SEN1");
        Missions.SetObjectives(save, sean, [Hashing.Joaat("SEN1_STEALTHKILL"), Hashing.Joaat("SEN1_SHOOTROPE")]);
        save = Reload(save);
        int descriptor = ChecklistRecord(save, sean.Hash) + 16;
        uint pointer = BinaryPrimitives.ReadUInt32BigEndian(save.Body.AsSpan(descriptor));
        var hashBlock = new Pso(save.Body, save.Sections[0]).Blocks[(int)(pointer & 0xFFFFF) - 1];
        switch (damage)
        {
            case "unknown objective":
                int start = (int)(BinaryPrimitives.ReadUInt32LittleEndian(save.Body.AsSpan(descriptor + 4)) << 12 | pointer >> 20);
                BinaryPrimitives.WriteUInt32BigEndian(save.Body.AsSpan(hashBlock.Offset + start), 0xDEADBEEF);
                break;
            case "missing block":
                BinaryPrimitives.WriteUInt32BigEndian(save.Body.AsSpan(descriptor), (pointer & 0xFFF00000) | 0xFFFFF);
                break;
            case "past the block":
                BinaryPrimitives.WriteUInt32LittleEndian(save.Body.AsSpan(descriptor + 4), 0xFF);
                break;
        }
        save = Reload(save);
        var checklist = save.Body.AsSpan(descriptor, 12).ToArray();

        // Reading does not throw; the mission just has no objective editor, and medals change as before.
        var damaged = Missions.Read(save)[sean.Index];
        Assert.Empty(damaged.Objectives);
        Assert.Throws<InvalidOperationException>(() => Missions.SetObjectives(save, damaged, []));
        Missions.SetMedal(save, damaged, Medal.Silver);
        Missions.SetMedal(save, Missions.Read(save)[sean.Index], Medal.Gold);
        Missions.SetMedal(save, Missions.Read(save)[sean.Index], Medal.Bronze);
        Missions.SetAllGold(save);
        var after = Reload(save);
        Assert.Equal(Medal.Gold, Missions.Read(after)[sean.Index].Medal);
        Assert.Equal(checklist, after.Body.AsSpan(ChecklistRecord(after, sean.Hash) + 16, 12).ToArray());
        Assert.Empty(after.BadChecksums());
    }

    [Fact]
    public void MissionsWithoutGoldObjectives_HaveNoMedalToChange()
    {
        // In the 100% save every story mission with objectives is gold, yet these stay bronze: the game grades them never.
        var save = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        var missions = Missions.Read(save);
        Assert.All(missions.Where(m => m.Info?.Kind == MissionKind.Story && m.Objectives.Count > 0), m => Assert.Equal(Medal.Gold, m.Medal));
        Assert.All(missions.Where(m => m.Info?.Kind == MissionKind.Stranger), m => Assert.False(m.HasMedal));
        var ungraded = missions.Where(m => m.Medal == Medal.Bronze && !m.HasMedal).ToList();
        Assert.Contains(ungraded, m => m.Info?.Kind == MissionKind.Stranger);
        Assert.Contains(ungraded, m => m.Code == "GUA1");
        Assert.Contains(ungraded, m => m.Info?.Kind == MissionKind.Side);

        var stranger = ungraded.First(m => m.Info?.Kind == MissionKind.Stranger);
        Assert.Throws<InvalidOperationException>(() => Missions.SetMedal(save, stranger, Medal.Gold));
        Missions.SetAllGold(save);
        var after = Missions.Read(Reload(save));
        Assert.All(ungraded, m => Assert.Equal(Medal.Bronze, after[m.Index].Medal));
    }

    [Theory]
    [InlineData(0, 1, Medal.Bronze)]
    [InlineData(1, 1, Medal.Gold)]
    [InlineData(1, 2, Medal.Silver)]
    [InlineData(1, 3, Medal.Bronze)]
    [InlineData(2, 3, Medal.Silver)]
    [InlineData(2, 5, Medal.Bronze)]
    [InlineData(3, 5, Medal.Silver)]
    public void ObjectiveGrade_UsesTheGameThresholds(int completed, int total, Medal expected) =>
        Assert.Equal(expected, Missions.GradeObjectives(completed, total));

    [Fact]
    public void Medal_Rules()
    {
        var s = Load();
        var ms = Missions.Read(s);
        if (ms.FirstOrDefault(m => !m.HasMedal) is { } plain)
            Assert.Throws<InvalidOperationException>(() => Missions.SetMedal(s, plain, Medal.Gold));

        var graded = ms.First(m => m.HasMedal);
        Assert.Throws<ArgumentOutOfRangeException>(() => Missions.SetMedal(s, graded, Medal.NoMedal));
        var other = graded.Medal == Medal.Bronze ? Medal.Silver : Medal.Bronze;
        Missions.SetMedal(s, graded, other);
        // The old entry still says the previous medal, so using it again must be refused.
        Assert.Throws<InvalidOperationException>(() => Missions.SetMedal(s, graded, Medal.Gold));
        Assert.Equal(other, Missions.Read(Reload(s))[graded.Index].Medal);
    }

    [Fact]
    public void Everything_Together_RoundTrips()
    {
        var s = Load();
        s.Title = "ALL EDITS";
        Money.SetCents(s, 98_765_43);
        Stats.Set(s, Stats.UniqueEncounters, 25);
        Honor.Set(s, 150);
        Missions.SetAllGold(s);
        s.Save(path, Corpus.Key);

        var after = Load();
        Assert.Equal("ALL EDITS", after.Title);
        Assert.Equal(98_765_43, Money.GetCents(after));
        Assert.Equal(25, Stats.Get(after, Stats.UniqueEncounters));
        Assert.Equal(150, Honor.Get(after));
        Assert.All(Missions.Read(after).Where(m => m.HasMedal), m => Assert.Equal(Medal.Gold, m.Medal));
        Assert.Equal(File.ReadAllBytes(path), after.Serialize(Corpus.Key));
    }

    [Fact]
    public void Save_KeepsBackupOfOriginal_AndLeavesNoTempFile()
    {
        var s = Load();
        s.Title = "first";
        var bak1 = s.Save(path, Corpus.Key);
        s.Title = "second";
        var bak2 = s.Save(path, Corpus.Key);

        Assert.NotNull(bak1);
        Assert.NotNull(bak2);
        Assert.NotEqual(bak1, bak2);                        // same second -> "-1" suffix instead of overwriting
        Assert.Equal(original, File.ReadAllBytes(bak1!));
        Assert.Equal("first", SaveFile.Load(bak2!, Corpus.Key).Title);
        Assert.Equal("second", Load().Title);
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
        Assert.Matches(@"^SRDR30000\.\d{8}-\d{6}(-\d+)?\.bak$", Path.GetFileName(bak1));
    }

    [Fact]
    public void Save_PreservesExistingTempFiles()
    {
        string otherFile = path + ".tmp";
        File.WriteAllText(otherFile, "unrelated file");
        Load().Save(path, Corpus.Key);
        Assert.Equal("unrelated file", File.ReadAllText(otherFile));
    }

    [Fact]
    public void Save_ToNewFile_ReturnsNoBackup()
    {
        var p = Path.Combine(dir, "new");
        Assert.Null(Load().Save(p, Corpus.Key));
        Assert.Equal(original, File.ReadAllBytes(p));
    }

    [Fact]
    public void Load_RejectsWrongKeyAndBadFiles()
    {
        var key = Corpus.Key.ToArray();
        key[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => SaveFile.Load(path, key));

        var cut = Path.Combine(dir, "cut");
        File.WriteAllBytes(cut, original[..(SaveFile.HeaderSize + 20)]);
        Assert.Throws<InvalidDataException>(() => SaveFile.Load(cut, Corpus.Key));
        File.WriteAllBytes(cut, original[..0x100]);
        Assert.Throws<InvalidDataException>(() => SaveFile.Load(cut, Corpus.Key));
        Assert.Throws<InvalidDataException>(() => SaveFile.PeekTitle(cut));
    }

    [Fact]
    public void PeekTitle_MatchesDecryptedTitle() =>
        Assert.Equal(Load().Title, SaveFile.PeekTitle(path));
}
