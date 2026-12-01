using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <param name="Index">The game's encounter type number (0-119).</param>
/// <param name="Code">The scripts' name for the type, e.g. SNAKE_BITE.</param>
/// <param name="TimesCompleted">How often this type was completed; 0 = never.</param>
public sealed record EncounterEntry(int Index, string Code, string Title, int TimesCompleted)
{
    public bool Done => TimesCompleted > 0;
}

/// <summary>
/// Random encounters ("beats" in the game's scripts). Per encounter type the scripts count completions in
/// Global_17504.f_42[type].f_0, and the first completion of a type adds 1 to the stat UNIQUE_BEATS_COMPLETED
/// (func_608 in every beat_*.c, decompiled build 1491.50). Those globals are saved as section S002's root struct,
/// 8 bytes per global: root field F1158799 -> field 78C73C0A is the array (120 elements of 0x40 bytes), element
/// field BEFAFA9B the count. Verified on every unedited save: types with a count == UNIQUE_BEATS_COMPLETED.
/// Type names come from func_254 in the beat scripts; numbers 25, 26 and 52 are unused.
/// Read-only: what marking a type as done would do to that encounter in the game is not known.
/// </summary>
public static class Encounters
{
    const uint RootField = 0xF1158799, ArrayField = 0x78C73C0A, CountField = 0xBEFAFA9B;

    /// <summary>All encounter types with their completion counts, or null if this save does not have the list.</summary>
    public static IReadOnlyList<EncounterEntry>? Read(SaveFile s)
    {
        foreach (var sec in s.Sections.Skip(1))
        {
            var pso = new Pso(s.Body, sec);
            if (pso.LocateStruct(RootField, ArrayField) is not { } array) continue;
            var elems = array.Struct.Fields.Where(f => f.Type == Pso.TypeStruct).OrderBy(f => f.Offset).ToList();
            if (elems.Count == 0 || !pso.Structs.TryGetValue(elems[0].Ref, out var el) || el.Length <= 0
                || pso.FindField(el.Hash, CountField) is not { Type: Pso.TypeInt } count) return null;
            var list = new List<EncounterEntry>();
            foreach (var f in elems)
            {
                int i = (f.Offset - elems[0].Offset) / el.Length;
                int n = BinaryPrimitives.ReadInt32BigEndian(s.Body.AsSpan(array.Offset + f.Offset + count.Offset));
                if (Codes.TryGetValue(i, out var code)) list.Add(new(i, code, Title(code), n));
                else if (n != 0) list.Add(new(i, $"#{i}", $"Unknown encounter #{i}", n));
            }
            return list;
        }
        return null;
    }

    /// <summary>Readable name for a code: proper names kept, the rest in sentence case.</summary>
    public static string Title(string code) => Titles.TryGetValue(code, out var t) ? t
        : char.ToUpperInvariant(code[0]) + code[1..].Replace('_', ' ').ToLowerInvariant();

    static readonly Dictionary<string, string> Titles = new()
    {
        ["BGN_TOWN_ENCOUNTER"] = "Bronte's gang in town",
        ["BRONTE_PATROL"] = "Bronte patrol",
        ["LEM_TOWN_ENCOUNTER"] = "Lemoyne Raiders in town",
        ["ODR_TOWN_ENCOUNTER"] = "O'Driscolls in town",
        ["DEL_LOBO_POSSE"] = "Del Lobo posse",
        ["LARAMIE_GANG_RUSTLING"] = "Laramie gang rustling",
        ["FUSSAR_CHASE"] = "Fussar chase",
        ["GANG_PED_ENCOUNTER"] = "Gang member encounter",
        ["DARK_ALLEY_STAB"] = "Dark alley stabbing",
        ["PISS_POT"] = "Chamber pot",
        ["WILD_MAN_CAVE"] = "Wild man's cave",
    };

    static readonly Dictionary<int, string> Codes = new()
    {
        [0] = "ANIMAL_ATTACK",
        [1] = "ANIMAL_MAULING",
        [2] = "APPROACH",
        [3] = "ARMS_DEAL",
        [4] = "BEAR_TRAP",
        [5] = "BOAT_ATTACK",
        [6] = "BOOBY_TRAP",
        [7] = "BOUNTY TRANSPORT",
        [8] = "BURNING_BODIES",
        [9] = "CAMPFIRE_AMBUSH",
        [10] = "CHAIN_GANG",
        [11] = "CHECKPOINT",
        [12] = "COACH_ROBBERY",
        [13] = "CORPSE_CART",
        [14] = "CRASHED_WAGON",
        [15] = "DEL_LOBO_POSSE",
        [16] = "DRUNK_CAMP",
        [17] = "ESCORT",
        [18] = "EXECUTIONS",
        [19] = "FLEEING_TRESPASSER",
        [20] = "FRIENDLY_OUTDOORSMAN",
        [21] = "FROZEN_TO_DEATH",
        [22] = "FUSSAR_CHASE",
        [23] = "GANG_CAMP_REMINDER",
        [24] = "GOLD_PANNER",
        [27] = "HORSE_RACE",
        [28] = "HOSTAGE_RESCUE",
        [29] = "INBRED_KIDNAP",
        [30] = "INJURED_RIDER",
        [31] = "KIDNAP_VICTIM",
        [32] = "RALLY_DISPUTE",
        [33] = "RALLY",
        [34] = "RALLY_SETUP",
        [35] = "LARAMIE_GANG_RUSTLING",
        [36] = "LOCKED_SAFE",
        [37] = "LONE_PRISONER",
        [38] = "LOST_FRIEND",
        [39] = "LOST_MAN",
        [40] = "MOONSHINE_CAMP",
        [41] = "MURDER_CAMPFIRE",
        [42] = "NAKED_SWIMMER",
        [43] = "OUTLAW_LOOTER",
        [44] = "OUTLAW_TRANSPORT",
        [45] = "SNAKE_BITE",
        [46] = "PLAYER_CAMP_ATTACK",
        [47] = "PLAYER_CAMP_STRANGER",
        [48] = "POISONED",
        [49] = "POSSE_BREAKOUT",
        [50] = "PRISON_WAGON",
        [51] = "RIFLE_PRACTICE",
        [53] = "SAVAGE_AFTERMATH",
        [54] = "SAVAGE_FIGHT",
        [55] = "SAVAGE_WARNING",
        [56] = "SAVAGE_WAGON",
        [57] = "SHARP_SHOOTER",
        [58] = "SKIPPING_STONES",
        [59] = "SPOOKED_HORSE",
        [60] = "STALKING_HUNTER",
        [61] = "STALKING_SHADOWS",
        [62] = "STRANDED_RIDER",
        [63] = "TRAFFIC_ATTACK",
        [64] = "TRAIN_HOLDUP",
        [65] = "TRAPPED_WOMAN",
        [66] = "TREASURE_HUNTER",
        [67] = "TORTURING_CAPTIVE",
        [68] = "TORCH_PROCESSION",
        [69] = "VOICE",
        [70] = "WAGON_THREAT",
        [71] = "WASHED_ASHORE",
        [72] = "WILDERNESS_HANGING",
        [73] = "WILD_MAN",
        [74] = "WILD_MAN_CAVE",
        [75] = "BANDITO_BREAKOUT",
        [76] = "BANDITO_EXECUTION",
        [77] = "BGN_TOWN_ENCOUNTER",
        [78] = "BRONTE_PATROL",
        [79] = "CONSEQUENCE",
        [80] = "DARK_ALLEY_AMBUSH",
        [81] = "DARK_ALLEY_BUM",
        [82] = "DARK_ALLEY_STAB",
        [83] = "DEAD_BODIES",
        [84] = "DEAD_JOHN",
        [85] = "DISABLED_BEGGAR",
        [86] = "DOMESTIC_DISPUTE",
        [87] = "DROWN_MURDER",
        [88] = "DRUNK_DUELER",
        [89] = "DUEL_BOASTER",
        [90] = "DUEL_WINNER",
        [91] = "FLEEING_FAMILY",
        [92] = "FOOT_ROBBERY",
        [93] = "FUNDRAISER",
        [94] = "GANG_PED_ENCOUNTER",
        [95] = "INTIMIDATION TACTICS",
        [96] = "LEM_TOWN_ENCOUNTER",
        [97] = "LOST_DOG",
        [98] = "LOST_DRUNK",
        [99] = "ODR_TOWN_ENCOUNTER",
        [100] = "ON_THE_RUN",
        [101] = "PARLOR_AMBUSH",
        [102] = "PEEPING_TOM",
        [103] = "PICKPOCKET",
        [104] = "PISS_POT",
        [105] = "POLICE_CHASE",
        [106] = "PUBLIC_HANGING",
        [107] = "RAT_INFESTATION",
        [108] = "ROWDY_DRUNKS",
        [109] = "SHOW_OFF",
        [110] = "SLUM_AMBUSH",
        [111] = "STREET_FIGHT",
        [112] = "TAUNTING",
        [113] = "TOWN_BURIAL",
        [114] = "TOWN_CONFRONTATION",
        [115] = "TOWN_ROBBERY",
        [116] = "TOWN_WIDOW",
        [117] = "TOWN_TERROR",
        [118] = "WEALTHY_COUPLE",
        [119] = "HERBALIST_CAMP",
    };

    /// <summary>Number of known encounter types.</summary>
    public static int KnownTypes => Codes.Count;
}
