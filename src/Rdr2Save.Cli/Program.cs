using System.Diagnostics;
using System.Globalization;
using Rdr2Save.Core;

try
{
    return args.FirstOrDefault() switch
    {
        "findkey" when args.Length == 3 => FindKey(args[1], args[2]),
        "info" when args.Length == 2 => ShowInfo(args[1]),
        "missions" when args.Length == 2 => ListMissions(args[1]),
        "encounters" when args.Length == 2 => ListEncounters(args[1]),
        "items" when args.Length == 2 => ListItems(args[1]),
        "setitem" when args.Length is 4 or 5 => SetItem(args[1], args[2], args[3], args.ElementAtOrDefault(4)),
        "roundtrip" when args.Length == 2 => CheckRoundTrip(args[1]),
        "setmoney" when args.Length is 3 or 4 => SetMoney(args[1], args[2], args.ElementAtOrDefault(3)),
        "setmedal" when args.Length is 4 or 5 => SetMedal(args[1], args[2], args[3], args.ElementAtOrDefault(4)),
        "setencounters" when args.Length is 3 or 4 => SetEncounters(args[1], args[2], args.ElementAtOrDefault(3)),
        "sethonor" when args.Length is 3 or 4 => SetHonor(args[1], args[2], args.ElementAtOrDefault(3)),
        "maketest" when args.Length == 3 => MakeTestSave(args[1], args[2]),
        _ => ShowUsage(),
    };
}
catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                           or System.Security.Cryptography.CryptographicException)
{
    Console.WriteLine($"Error: {e.Message}");
    return 5;
}
catch (Exception e) when (e is IndexOutOfRangeException or OverflowException)
{
    // A damaged save can point the PSO reader past its data.
    Console.WriteLine($"Error: the save's data is not in the expected format ({e.Message}).");
    return 5;
}

static int ShowUsage()
{
    Console.WriteLine("usage: findkey <save> <RDR2.exe|--process> | info <save> | missions <save> | encounters <save> | roundtrip <save>\n" +
                      "       setmoney <save> <dollars> [out] | setmedal <save> <code|all> <gold|silver|bronze> [out]\n" +
                      "       setencounters <save> <count|list> [out] | sethonor <save> <value> [out] | items <save>\n" +
                      "       setitem <save> <ITEM_NAME> <count> [out] | maketest <save> <outdir>");
    return 1;
}

static int FindKey(string savePath, string source)
{
    var target = KeyFinder.FindZeroBlockCiphertext(File.ReadAllBytes(savePath));
    var sw = Stopwatch.StartNew();
    byte[]? key = source == "--process"
        ? KeyFinder.ScanProcess("RDR2", target)
        : KeyFinder.ScanFile(source, target);
    Console.WriteLine($"scanned in {sw.Elapsed.TotalSeconds:F1}s");
    if (key == null)
    {
        Console.WriteLine("KEY NOT FOUND");
        return 2;
    }
    try
    {
        SaveFile.Load(savePath, key);
    }
    catch (InvalidDataException e)
    {
        Console.WriteLine($"Candidate key rejected: {e.Message}");
        return 2;
    }
    // Nothing is stored: the other commands read the key from the installed game each time.
    Console.WriteLine($"FOUND AES-{key.Length * 8} key (not stored)");
    return 0;
}

static int ShowInfo(string savePath)
{
    var save = Open(savePath).Save;
    Console.WriteLine($"{save.Title}\n{save.Timestamp:u}\ncash ${Money.GetCents(save) / 100m:0.00}");
    Console.WriteLine($"unique random encounters {Stats.Get(save, Stats.UniqueEncounters)?.ToString() ?? "-"} " +
                      $"(list: {Encounters.Read(save)?.Count(e => e.Done).ToString() ?? "-"} of {Encounters.KnownTypes} types done)");
    if (Honor.Get(save) is int honor)
    {
        int limit = Honor.Limit(save);
        var levels = Honor.LevelsReached(save);
        Console.WriteLine($"honor {honor} (rank {Honor.Rank(honor)}/16, allowed -{limit}..{limit}, " +
                          $"levels reached good {levels?.Good} bad {levels?.Bad})");
    }
    else
    {
        Console.WriteLine("honor -");
    }

    var missions = Missions.Read(save);
    int gold = missions.Count(m => m.HasMedal && m.Medal == Medal.Gold);
    int silver = missions.Count(m => m.HasMedal && m.Medal == Medal.Silver);
    int bronze = missions.Count(m => m.HasMedal && m.Medal == Medal.Bronze);
    string goldRush = Achievements.Get(save, Achievements.GoldRush)?.ToString() ?? "-";
    Console.WriteLine($"missions {missions.Count} (gold {gold}, silver {silver}, bronze {bronze}, " +
                      $"no medal {missions.Count(m => !m.HasMedal)}), Gold Rush {goldRush}/{Achievements.GoldRushGoal}");
    foreach (var section in save.Sections)
        Console.WriteLine($"  {section.Name} hash=0x{section.NameHash:X8} off=0x{section.Offset:X} pso=0x{section.PsoSize:X} " +
                          (section.ChksOffset < 0 ? "chks=NONE" : $"chks=0x{save.StoredChecksum(section):X8}@0x{section.ChksOffset:X}"));
    return 0;
}

static int ListMissions(string savePath)
{
    var save = Open(savePath).Save;
    foreach (var chapter in Missions.Read(save).GroupBy(mission => mission.GroupOrder).OrderBy(chapter => chapter.Key))
    {
        Console.WriteLine(MissionCatalog.GroupName(chapter.Key));
        foreach (var mission in chapter)
            Console.WriteLine($"  {mission.Index,3}  {mission.Code,-8} {(mission.HasMedal ? mission.Medal.ToString() : "-"),-7} {mission.Info?.Kind.ToString() ?? "?",-8}  {mission.Title}");
    }
    return 0;
}

static int ListEncounters(string savePath)
{
    var save = Open(savePath).Save;
    var encounters = Encounters.Read(save) ?? throw new InvalidDataException("The random encounter list was not found in this save.");
    Console.WriteLine($"{encounters.Count(encounter => encounter.Done)} of {encounters.Count} encounter types done (counter: {Stats.Get(save, Stats.UniqueEncounters)?.ToString() ?? "-"})");
    foreach (var encounter in encounters.OrderByDescending(encounter => encounter.Done).ThenBy(encounter => encounter.Title))
        Console.WriteLine($"  {(encounter.Done ? $"done x{encounter.TimesCompleted}" : "-"),-8} {encounter.Index,3}  {encounter.Code,-24} {encounter.Title}");
    return 0;
}

static int ListItems(string savePath)
{
    var save = Open(savePath).Save;
    foreach (var slot in Inventory.Stacks(save).GroupBy(item => item.Slot))
    {
        Console.WriteLine(slot.Key == Inventory.Satchel ? "Satchel" : slot.Key == Inventory.TrapperBank ? "Kept by the trapper" : "Given to Pearson");
        foreach (var item in slot.OrderBy(item => item.Kind).ThenBy(item => item.Title))
            Console.WriteLine($"  {item.Quantity,5}{(item.CountEditable ? " " : "*")} {item.Name,-44} {item.Title}");
    }
    Console.WriteLine("* count not editable");
    return 0;
}

static int SetItem(string savePath, string itemName, string countText, string? outputPath)
{
    if (!int.TryParse(countText, out var count) || count < 1 || count > Inventory.MaxCount)
    {
        Console.WriteLine($"Count must be 1..{Inventory.MaxCount}.");
        return 1;
    }
    var (save, key) = Open(savePath);
    var matches = Inventory.Stacks(save).Where(item => item.Name.Equals(itemName, StringComparison.OrdinalIgnoreCase)).ToList();
    if (matches.Count == 0)
    {
        Console.WriteLine($"No '{itemName}' in the satchel (see 'items').");
        return 1;
    }
    if (matches.FirstOrDefault(item => !item.CountEditable) is { } fixedItem)
    {
        Console.WriteLine($"{fixedItem.Title}: its count cannot be changed.");
        return 1;
    }
    foreach (var item in matches)
    {
        Inventory.SetQuantity(save, item, count);
        Console.WriteLine($"{item.Title}: {item.Quantity} -> {count}");
    }
    Console.WriteLine($"-> {WriteSave(save, key, savePath, outputPath)}");
    return 0;
}

static int CheckRoundTrip(string savePath)
{
    var raw = File.ReadAllBytes(savePath);
    var key = SaveKey.Find(savePath);
    bool same = SaveFile.Load(savePath, key).Serialize(key).AsSpan().SequenceEqual(raw);
    Console.WriteLine(same ? "ROUNDTRIP OK (byte-identical)" : "ROUNDTRIP MISMATCH");
    return same ? 0 : 3;
}

static int SetMoney(string savePath, string amountText, string? outputPath)
{
    if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var dollars)
        || dollars < 0 || dollars > Money.MaxCents / 100m || dollars * 100 != decimal.Truncate(dollars * 100))
    {
        Console.WriteLine("Amount must be 0..999999999.99 dollars with at most 2 decimals, e.g. 1355.71");
        return 1;
    }
    var (save, key) = Open(savePath);
    long before = Money.GetCents(save);
    Money.SetCents(save, (long)(dollars * 100));
    Console.WriteLine($"cash ${before / 100m:0.00} -> ${dollars:0.00} -> {WriteSave(save, key, savePath, outputPath)}");
    return 0;
}

static int SetMedal(string savePath, string missionCode, string medalText, string? outputPath)
{
    if (!Enum.TryParse<Medal>(medalText, true, out var medal) || medal is not (Medal.Bronze or Medal.Silver or Medal.Gold))
    {
        Console.WriteLine("Medal must be gold, silver or bronze.");
        return 1;
    }
    var (save, key) = Open(savePath);
    var targets = Missions.Read(save)
        .Where(mission => missionCode.Equals("all", StringComparison.OrdinalIgnoreCase) ? mission.HasMedal : mission.Code.Equals(missionCode, StringComparison.OrdinalIgnoreCase))
        .ToList();
    if (targets.Count == 0)
    {
        Console.WriteLine($"No completed mission '{missionCode}' in this save.");
        return 1;
    }
    int changed = 0;
    foreach (var mission in targets)
    {
        if (!mission.HasMedal)
        {
            Console.WriteLine($"{mission.Title}: completed without medal, left as is.");
            continue;
        }
        if (mission.Medal == medal && !(medal == Medal.Gold && mission.NeedsGoldObjectives)) continue;
        Missions.SetMedal(save, mission, medal);
        Console.WriteLine(mission.Medal == medal
            ? $"{mission.Title}: completed gold objectives"
            : $"{mission.Title}: {mission.Medal} -> {medal}");
        changed++;
    }
    if (changed == 0)
    {
        Console.WriteLine(targets.Any(mission => mission.HasMedal) ? $"Already {medal}; nothing written." : "Nothing written.");
        return 0;
    }
    Console.WriteLine($"{changed} mission(s) updated -> {WriteSave(save, key, savePath, outputPath)}");
    return 0;
}

static int SetEncounters(string savePath, string countText, string? outputPath)
{
    int count = 0;
    bool fromList = countText.Equals("list", StringComparison.OrdinalIgnoreCase);
    if (!fromList && (!int.TryParse(countText, out count) || count < 0 || count > 1000))
    {
        Console.WriteLine("Count must be 0..1000, or 'list'.");
        return 1;
    }
    var (save, key) = Open(savePath);
    if (fromList) count = Encounters.Read(save)?.Count(e => e.Done) ?? throw new InvalidDataException("The random encounter list was not found in this save.");
    int before = Stats.Get(save, Stats.UniqueEncounters) ?? throw new InvalidDataException("Encounter counter not in this save.");
    Stats.Set(save, Stats.UniqueEncounters, count);
    Console.WriteLine($"unique random encounters {before} -> {count} -> {WriteSave(save, key, savePath, outputPath)}");
    return 0;
}

static int SetHonor(string savePath, string honorText, string? outputPath)
{
    if (!int.TryParse(honorText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var honor))
    {
        Console.WriteLine("Honor must be a whole number, e.g. 240 or -100.");
        return 1;
    }
    var (save, key) = Open(savePath);
    int before = Honor.Get(save) ?? throw new InvalidDataException("Honor was not found in this save.");
    int limit = Honor.Limit(save);
    if (honor < -limit || honor > limit)
    {
        Console.WriteLine($"Honor must be -{limit}..{limit} in this save.");
        return 1;
    }
    Honor.Set(save, honor);
    Console.WriteLine($"honor {before} -> {honor} -> {WriteSave(save, key, savePath, outputPath)}");
    return 0;
}

static int MakeTestSave(string savePath, string outputDirectory)
{
    // Change a covered padding byte so the game must validate the new checksum.
    var (save, key) = Open(savePath);
    var last = save.Sections[^1];
    int relativeOffset = save.Body.AsSpan(last.PsoOffset, last.PsoSize).IndexOf("pppp"u8);
    int paddingOffset = last.PsoOffset + relativeOffset;
    if (relativeOffset < 0 || last.ChksOffset < 0 || paddingOffset >= last.ChksOffset)
    {
        Console.WriteLine($"No 'pppp' padding before CHKS in {last.Name}; nothing written.");
        return 4;
    }
    save.Body[paddingOffset] ^= 0x01;
    save.Title = $"EDITOR TEST - {save.Title}";
    var outPath = Path.Combine(outputDirectory, "EDITOR_TEST", Path.GetFileName(savePath));
    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
    File.WriteAllBytes(outPath, save.Serialize(key));
    Console.WriteLine($"{outPath}: flipped {last.Name} byte at plain 0x{paddingOffset:X}, title -> '{save.Title}', checksums recomputed");
    return 0;
}

// The key is read from the installed game (about a second), once per command.
static (SaveFile Save, byte[] Key) Open(string savePath)
{
    var key = SaveKey.Find(savePath);
    return (SaveFile.Load(savePath, key), key);
}

static string WriteSave(SaveFile save, byte[] key, string savePath, string? outputPath)
{
    if (outputPath == null)
    {
        save.Save(savePath, key);
        return savePath;
    }

    string fullPath = Path.GetFullPath(outputPath);
    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    File.WriteAllBytes(fullPath, save.Serialize(key));
    return outputPath;
}
