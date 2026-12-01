using System.Security.Cryptography;
using Rdr2Save.Core;

namespace Rdr2Save.Tests;

/// <summary>Pure logic, no save files needed.</summary>
public class LogicTests
{
    [Fact]
    public void Joaat_MatchesKnownRageHashes()
    {
        Assert.Equal(0xB779A091u, Hashing.Joaat("adder"));        // GTA V "adder" model hash
        Assert.Equal(Hashing.Joaat("adder"), Hashing.Joaat("ADDER"));
        Assert.Equal(Hashing.Joaat("adder"), Hashing.Joaat("adder"u8));
    }

    [Fact]
    public void JoaatSigned_DiffersOnlyForHighBytes()
    {
        Assert.Equal(Hashing.Joaat("plain ascii"u8, 7), Hashing.JoaatSigned("plain ascii"u8, 7));
        Assert.NotEqual(Hashing.Joaat(new byte[] { 0x80 }), Hashing.JoaatSigned(new byte[] { 0x80 }));
    }

    [Theory]
    [InlineData(0, 9)] [InlineData(40, 9)] [InlineData(79, 9)] [InlineData(80, 10)] [InlineData(239, 13)]
    [InlineData(240, 14)] [InlineData(320, 16)] [InlineData(-1, 8)] [InlineData(-80, 7)] [InlineData(-240, 3)]
    [InlineData(-320, 1)]
    public void HonorRank_MatchesGameScript(int honor, int rank) => Assert.Equal(rank, Honor.Rank(honor));

    [Fact]
    public void MissionCatalog_KnowsSpecialCases()
    {
        Assert.True(MissionCatalog.Count >= 255);
        var nbd = MissionCatalog.Find(Hashing.Joaat("NBD1"));
        Assert.Equal("Banking, the Old American Art", nbd!.Title);
        Assert.Equal(MissionKind.Story, nbd.Kind);
        Assert.Equal(4, nbd.Chapter);
        // The entry every save has after "Eastward Bound" is Pearson's camp item request.
        Assert.Equal(0x2F560AFEu, Hashing.Joaat("IRPRRB"));
        var rabbit = MissionCatalog.Find(0x2F560AFE)!;
        Assert.Equal(("IRPRRB", "Pearson has asked for a rabbit", MissionKind.CampRequest), (rabbit.Code, rabbit.Title, rabbit.Kind));
        Assert.Equal(12, MissionCatalog.GroupOrder(rabbit));
        Assert.Equal("High and Low Finance", MissionCatalog.Find(Hashing.Joaat("CABR01"))!.Title);
        // Every code the game can record has an entry: 230 registered missions (incl. FIN3/TL21 without a title),
        // 21 camp item requests and CABR01.
        Assert.Equal(21, new[] { "IRBLPM", "IRCHEF", "IRCHMS", "IRCHOL", "IRDTPI", "IRHOBK", "IRHOGN", "IRJKPD", "IRJKTH", "IRJVOL",
            "IRKIBR", "IRLNPW", "IRMBFP", "IRMLPM", "IRPRRB", "IRPRNC", "IRSDHM", "IRSNWH", "IRSUSE", "IRTLNL", "IRUNRM" }
            .Count(c => MissionCatalog.Find(Hashing.Joaat(c))?.Kind == MissionKind.CampRequest));
        Assert.NotNull(MissionCatalog.Find(Hashing.Joaat("FIN3")));
        Assert.NotNull(MissionCatalog.Find(Hashing.Joaat("TL21")));
        Assert.Equal(6, MissionCatalog.Find(Hashing.Joaat("RDOPN"))!.Chapter);
        Assert.Null(MissionCatalog.Find(0x12345678));
    }

    [Theory]
    [InlineData("SNAKE_BITE", "Snake bite")]
    [InlineData("BOUNTY TRANSPORT", "Bounty transport")]
    [InlineData("PISS_POT", "Chamber pot")]
    [InlineData("ODR_TOWN_ENCOUNTER", "O'Driscolls in town")]
    public void EncounterTitles_AreReadable(string code, string title) => Assert.Equal(title, Encounters.Title(code));

    [Theory]
    [InlineData("CONSUMABLE_TONIC", "Miracle Tonic")]
    [InlineData("CONSUMABLE_MEDICINE", "Health Cure")]
    [InlineData("AMMO_REVOLVER", "Revolver Cartridges - Regular")]
    [InlineData("CURRENCY_CASH", "Money")]
    public void ItemCatalog_UsesTheGamesNames(string name, string text)
    {
        var item = ItemCatalog.Find(Hashing.Joaat(name));
        Assert.Equal(name, item!.Name);
        Assert.Equal(text, item.Text);
    }

    [Fact]
    public void MissionCatalog_GroupsInGameOrder()
    {
        Assert.Equal(2, MissionCatalog.GroupOrder(new("X", "x", MissionKind.Side, 2)));
        Assert.Equal(10, MissionCatalog.GroupOrder(new("X", "x", MissionKind.Stranger, null)));
        Assert.Equal(11, MissionCatalog.GroupOrder(new("X", "x", MissionKind.Bounty, null)));
        Assert.Equal(12, MissionCatalog.GroupOrder(new("X", "x", MissionKind.CampRequest, null)));
        Assert.Equal(13, MissionCatalog.GroupOrder(null));
        Assert.Equal("Epilogue 2: Beecher's Hope", MissionCatalog.GroupName(8));
        Assert.Equal("Camp Item Requests", MissionCatalog.GroupName(12));
        Assert.Equal("Other", MissionCatalog.GroupName(13));
    }

    [Fact]
    public void KeyFinder_FindsKeyHiddenInData()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        using var aes = Aes.Create();
        aes.Key = key;

        // A fake "save": header, then mostly zero blocks plus some noise, ECB-encrypted.
        var plain = new byte[16 * 400];
        RandomNumberGenerator.Fill(plain.AsSpan(0, 16 * 50));
        var save = new byte[SaveFile.HeaderSize].Concat(aes.EncryptEcb(plain, PaddingMode.None)).ToArray();
        var target = KeyFinder.FindZeroBlockCiphertext(save);
        Assert.Equal(aes.EncryptEcb(new byte[16], PaddingMode.None), target);

        // A fake "executable" with the key at an odd offset.
        var exe = RandomNumberGenerator.GetBytes(300_000);
        key.CopyTo(exe, 123_457);
        Assert.Equal(key, KeyFinder.Scan(exe, target));
        Assert.Null(KeyFinder.Scan(RandomNumberGenerator.GetBytes(50_000), target));
    }

    [Fact]
    public void SaveSlots_FindIn_ListsMainSlotsInTheChosenFolderAndUpToThreeLevelsBelow()
    {
        var root = Path.Combine(Path.GetTempPath(), $"rdr2-slots-{Guid.NewGuid():N}");
        try
        {
            var profile = Directory.CreateDirectory(Path.Combine(root, "Profiles", "ABCD1234")).FullName;
            foreach (var name in new[] { "SRDR30000", "SRDR30001", "SRDR30001.bak", "SRDR30002.20261201-120000.bak", "notes.txt" })
                File.WriteAllText(Path.Combine(profile, name), "");
            File.WriteAllText(Path.Combine(root, "SRDR30003"), "");
            var tooDeep = Directory.CreateDirectory(Path.Combine(profile, "a", "b", "c", "d")).FullName;
            File.WriteAllText(Path.Combine(tooDeep, "SRDR30009"), "");

            Assert.Equal(new[] { "SRDR30000", "SRDR30001", "SRDR30003" }, SaveSlots.FindIn(root).Select(Path.GetFileName).Order());
            Assert.Equal(new[] { "SRDR30000", "SRDR30001" }, SaveSlots.FindIn(profile).Select(Path.GetFileName).Order());
            Assert.Empty(SaveSlots.FindIn(Path.Combine(root, "missing")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
