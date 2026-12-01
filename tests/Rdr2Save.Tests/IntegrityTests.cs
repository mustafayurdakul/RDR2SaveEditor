using System.Buffers.Binary;
using Rdr2Save.Core;

namespace Rdr2Save.Tests;

/// <summary>
/// On every save: apply every edit the app offers at once, write the file, and check byte by byte that nothing
/// outside the edited values (and the checksums, which must change with them) differs from the original.
/// </summary>
public class IntegrityTests
{
    static SaveFile Reload(SaveFile s)
    {
        var p = Path.Combine(Path.GetTempPath(), $"rdr2-integrity-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(p, s.Serialize(Corpus.Key));
            return SaveFile.Load(p, Corpus.Key);
        }
        finally { File.Delete(p); }
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void AllEdits_TouchOnlyTheirOwnBytes(string file)
    {
        var before = SaveFile.Load(file, Corpus.Key);
        var s = SaveFile.Load(file, Corpus.Key);

        // Where each value lives, found on the unedited save.
        var allowed = new HashSet<int>();
        void Allow(int offset, int length)
        {
            for (int word = offset & ~3; word < offset + length; word += 4)
                allowed.Add(word);
        }

        var cash = Inventory.Read(s).Single(i => i.Hash == Inventory.CashItem);
        Allow(cash.Offset, 8);
        Allow(Stats.Offset(s, Hashing.Joaat("CAREER_CASH"))!.Value, 4);
        Allow(Stats.Offset(s, Stats.UniqueEncounters)!.Value, 4);
        var honor = Honor.Locate(s)!;
        Allow(honor.Honor, 4);
        Allow(honor.Highest, 4);
        Allow(honor.Lowest, 4);
        Allow(Stats.Offset(s, Honor.Stat)!.Value, 4);
        var graded = Missions.Read(s).Where(m => m.HasMedal && m.Medal != Medal.Gold).ToList();
        var repairs = Missions.Read(s).Where(m => m.NeedsGold).ToList();
        var checklistHashes = repairs.Where(m => m.NeedsGoldObjectives).Select(m => m.Hash).ToHashSet();
        var originalPso = new Pso(s.Body, s.Sections[0]);
        foreach (int record in originalPso.Instances(0x20F87B1F))
            if (checklistHashes.Contains(BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(record + 8))))
                Allow(record + 16, 12);
        foreach (var m in graded) Allow(m.Offset, 4);
        if (Achievements.Offset(s, Achievements.GoldRush) is int gr) Allow(gr, 4);

        // Gold Rush as the game would advance it, one new gold at a time.
        int? rush = Achievements.Get(s, Achievements.GoldRush);
        if (rush is int r)
        {
            int golds = Missions.Read(s).Count(m => m.Medal == Medal.Gold && MissionCatalog.CountsForGoldRush(m.Code));
            foreach (var m in graded.Where(m => MissionCatalog.CountsForGoldRush(m.Code)))
                r = Math.Max(r, Math.Min(Math.Min(r + 1, Achievements.GoldRushGoal), ++golds));
            rush = r;
        }

        // Every edit at once, to values that differ from the current ones.
        long originalCents = Money.GetCents(s);
        long cents = originalCents < 1_000_000 ? originalCents + 12_345 : originalCents - 12_345;
        int originalEncounters = Stats.Get(s, Stats.UniqueEncounters) ?? 0;
        int enc = originalEncounters < 25 ? originalEncounters + 3 : originalEncounters - 3;
        int limit = Honor.Limit(s);
        int newHonor = Honor.Get(s) >= 0 ? -limit : limit;      // the far end: both level fields may rise
        s.Title = "Integrity check ✓";
        Money.SetCents(s, cents);
        Stats.Set(s, Stats.UniqueEncounters, enc);
        Honor.Set(s, newHonor);
        Assert.Equal(repairs.Count, Missions.SetAllGold(s));
        var after = Reload(s);

        // Every value reads back.
        Assert.Equal("Integrity check ✓", after.Title);
        Assert.Equal(cents, Money.GetCents(after));
        Assert.Equal(Math.Min(cents, int.MaxValue), Money.GetStatCents(after));
        Assert.Equal(enc, Stats.Get(after, Stats.UniqueEncounters));
        Assert.Equal(newHonor, Honor.Get(after));
        Assert.Equal(newHonor, Stats.Get(after, Honor.Stat));
        Assert.All(Missions.Read(after).Where(m => m.HasMedal), m => Assert.Equal(Medal.Gold, m.Medal));
        Assert.DoesNotContain(Missions.Read(after), m => m.NeedsGold);
        Assert.Equal(rush, Achievements.Get(after, Achievements.GoldRush));
        Assert.Empty(after.BadChecksums());

        // New objective lists go at the end of the game's hash block. Everything after it moves up together,
        // and only the size and offset fields that describe that move change.
        var secs = before.Sections;
        int growth = after.Body.Length - before.Body.Length;
        int psin = secs[0].PsoOffset;
        int map = psin + BinaryPrimitives.ReadInt32BigEndian(before.Body.AsSpan(psin + 4));
        var blocks = originalPso.Blocks;
        var newBlocks = new Pso(after.Body, after.Sections[0]).Blocks;
        int hash = blocks.ToList().FindIndex(b => b.StructHash == 6);
        int movedFrom = before.Body.Length;   // body offsets from here on moved up by growth
        Assert.Equal(blocks.Select(b => b.StructHash), newBlocks.Select(b => b.StructHash));
        if (hash >= 0)
        {
            var hashBlock = blocks[hash];
            movedFrom = blocks.Where(b => b.Offset >= hashBlock.Offset + hashBlock.Length).Select(b => b.Offset).DefaultIfEmpty(map).Min();
            Assert.True(newBlocks[hash].Length >= hashBlock.Length);
            Allow(map + 24 + hash * 16 + 12, 4);                                       // its length
            Allow(hashBlock.Offset + hashBlock.Length, movedFrom - hashBlock.Offset - hashBlock.Length);   // its padding
        }
        for (int i = 0; i < blocks.Count; i++)
        {
            bool moved = blocks[i].Offset >= movedFrom;
            Assert.Equal(blocks[i].Offset + (moved ? growth : 0), newBlocks[i].Offset);
            if (i != hash) Assert.Equal(blocks[i].Length, newBlocks[i].Length);
            if (moved) Allow(map + 24 + i * 16 + 4, 4);
        }
        Assert.True(growth >= 0 && growth % 16 == 0);
        Assert.Equal(secs[0].PsoSize + growth, after.Sections[0].PsoSize);
        Allow(12, 4);
        Allow(psin + 4, 4);
        for (int i = 1; i < secs.Count; i++)
        {
            Assert.Equal(secs[i].Offset + growth, after.Sections[i].Offset);
            Allow(0x14 + (i - 1) * 16 + 8, 4);
        }
        // Compare every original word at its corresponding location after the move.
        for (int o = 0; o < before.Body.Length; o += 4)
        {
            int shift = o < movedFrom ? 0 : growth;
            if (before.Body.AsSpan(o, 4).SequenceEqual(after.Body.AsSpan(o + shift, 4))) continue;
            bool chks = secs.Any(x => o >= x.ChksOffset + 8 && o < x.ChksOffset + 16);
            Assert.True(allowed.Contains(o) || chks, $"unexpected change at body 0x{o:X}");
        }

        // Header: only the title (0x004..0x104) and the header checksum (0x10C) may change.
        for (int o = 0; o < SaveFile.HeaderSize; o++)
            if (before.Header[o] != after.Header[o])
                Assert.True(o is >= 4 and < 0x104 or >= 0x10C, $"unexpected header change at 0x{o:X}");
        Assert.Equal(before.Timestamp, after.Timestamp);

        // Things no edit should affect stay exactly as they were.
        Assert.Equal(Encounters.Read(before), Encounters.Read(after));
        // Items after the hash block sit at new offsets when an objective list grew it.
        Assert.Equal(Inventory.Read(before).Where(i => i.Hash != Inventory.CashItem).Select(i => i with { Offset = 0 }),
            Inventory.Read(after).Where(i => i.Hash != Inventory.CashItem).Select(i => i with { Offset = 0 }));
        Assert.Equal(Missions.Read(before).Select(m => (m.Hash, m.Timestamp)), Missions.Read(after).Select(m => (m.Hash, m.Timestamp)));
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void HonorLevels_AreConsistent(string file)
    {
        // As the game keeps them: the highest good/bad level reached is at least the current one.
        var s = SaveFile.Load(file, Corpus.Key);
        int honor = Honor.Get(s)!.Value;
        var (good, bad) = Honor.LevelsReached(s)!.Value;
        Assert.InRange(good, 0, 8);
        Assert.InRange(bad, 0, 8);
        if (honor > 0) Assert.True(good >= Honor.Level(honor), $"good level {good} < {Honor.Level(honor)}");
        if (honor < 0) Assert.True(bad >= Honor.Level(honor), $"bad level {bad} < {Honor.Level(honor)}");
    }

    [Theory, MemberData(nameof(Corpus.All), MemberType = typeof(Corpus))]
    public void GoldRush_NeverExceedsCountingGolds(string file)
    {
        var s = SaveFile.Load(file, Corpus.Key);
        if (Achievements.Get(s, Achievements.GoldRush) is not int rush) return;   // no gold yet: no entry
        int golds = Missions.Read(s).Count(m => m.Medal == Medal.Gold && MissionCatalog.CountsForGoldRush(m.Code));
        Assert.InRange(rush, 0, Math.Min(Achievements.GoldRushGoal, golds));
    }

    [Fact]
    public void GoldRush_AdvancesOnlyForCountingMissions_LikeTheGame()
    {
        var s = SaveFile.Load(Corpus.Unedited.First(), Corpus.Key);
        int start = Achievements.Get(s, Achievements.GoldRush)!.Value;
        var ms = Missions.Read(s);

        // A stranger mission does not count.
        var stranger = ms.FirstOrDefault(m => m.HasMedal && m.Medal != Medal.Gold && !MissionCatalog.CountsForGoldRush(m.Code));
        if (stranger != null)
        {
            Missions.SetMedal(s, stranger, Medal.Gold);
            Assert.Equal(start, Achievements.Get(s, Achievements.GoldRush));
        }

        // A story mission's first gold counts once.
        var story = Missions.Read(s).First(m => m.HasMedal && m.Medal != Medal.Gold && MissionCatalog.CountsForGoldRush(m.Code));
        Missions.SetMedal(s, story, Medal.Gold);
        Assert.Equal(start + 1, Achievements.Get(s, Achievements.GoldRush));

        // Taking the gold away and giving it back does not count twice; the game never lowers progress either.
        var again = Missions.Read(s)[story.Index];
        Missions.SetMedal(s, again, Medal.Silver);
        Assert.Equal(start + 1, Achievements.Get(s, Achievements.GoldRush));
        Missions.SetMedal(s, Missions.Read(s)[story.Index], Medal.Gold);
        Assert.InRange(Achievements.Get(s, Achievements.GoldRush)!.Value, start + 1,
            Missions.Read(s).Count(m => m.Medal == Medal.Gold && MissionCatalog.CountsForGoldRush(m.Code)));
    }

    [Fact]
    public void GoldRush_StopsAtTheGoal()
    {
        var s = SaveFile.Load(Path.Combine(Corpus.FullDir, "SRDR30015"), Corpus.Key);
        Assert.Equal(Achievements.GoldRushGoal, Achievements.Get(s, Achievements.GoldRush));
        Missions.SetAllGold(s);
        Assert.Equal(Achievements.GoldRushGoal, Achievements.Get(s, Achievements.GoldRush));
    }

    [Fact]
    public void HonorChange_RaisesTheLevelReached_LikeTheGame()
    {
        var s = SaveFile.Load(Corpus.Unedited.First(), Corpus.Key);
        var (good, bad) = Honor.LevelsReached(s)!.Value;
        Honor.Set(s, -200);                               // level 5 on the bad side
        Assert.Equal((good, Math.Max(bad, 5)), Honor.LevelsReached(s)!.Value);
        Honor.Set(s, 39);                                 // level 0: nothing rises
        Assert.Equal((good, Math.Max(bad, 5)), Honor.LevelsReached(s)!.Value);
        Honor.Set(s, Honor.Limit(s));                     // top level on the good side
        Assert.Equal(Honor.Level(Honor.Limit(s)), Honor.LevelsReached(s)!.Value.Good);
        Honor.Set(s, 0);                                  // never lowered
        Assert.Equal(Honor.Level(Honor.Limit(s)), Honor.LevelsReached(s)!.Value.Good);
    }

    [Theory]
    [InlineData(0, 0)] [InlineData(39, 0)] [InlineData(40, 1)] [InlineData(-79, 1)] [InlineData(-80, 2)]
    [InlineData(240, 6)] [InlineData(-320, 8)] [InlineData(400, 8)]
    public void HonorLevel_MatchesGameScript(int honor, int level) => Assert.Equal(level, Honor.Level(honor));
}
