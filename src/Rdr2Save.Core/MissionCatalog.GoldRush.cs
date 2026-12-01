namespace Rdr2Save.Core;

public static partial class MissionCatalog
{
    /// <summary>
    /// Missions whose first gold medal advances the Gold Rush achievement (flow_controller func_862: a mission from the
    /// story table, or a side mission whose registration flags have bit 0 or bit 25 set, init_all_sp.c func_71).
    /// Strangers, bounties, camp requests and the rest do not count.
    /// </summary>
    static readonly HashSet<string> GoldRushCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        // Story table (func_282), all of them:
        "AB21", "BE22", "BOU1", "BRT1", "BRT2", "BRT3", "CRN1", "DST1", "DST3", "DST5", "FIN1", "FIN2", "FIN3", "FUD1", "FUS1", "FUS2", "GNG1", "GNG2", "GNG3", "GRY1", "GRY2", "GRY3", "GUA1", "GUA2", "GUA3", "HNT1", "IND1", "IND3", "LAR1", "MAR1", "MAR2", "MAR4", "MAR5", "MAR6", "MAR7", "MAR8", "MR52", "MR53", "MRY1", "MRY3", "MUD1", "MUD2", "MUD3", "MUD4", "MUD5", "MUD6", "NBD1", "NTS1", "NTS2", "NTS3", "NTV1", "NTV2", "NTV3", "ODR4", "REV1", "SAD2", "SAD3", "SAD4", "SAD5", "SAL1", "SEN1", "SMG2", "SUS1", "TL21", "TRE1", "TRN1", "TRN2", "TRN3", "TRN4", "UTP1", "UTP2", "WNT1", "WNT2", "WNT4",
        // Side missions with flag 1 or 1 << 25 (func_71):
        "RABI1", "RBNP10", "RBNP11", "RBNP12", "RBRT0", "RCHRB", "RDOPN", "RDOWN1", "RDOWNA", "RDOWN2", "RDOWN3", "RDST2", "RDST61", "RDST62", "RDTC1", "RDTC2", "RDCH3", "RXCF1", "RGNG01", "RGNG02", "RHMR0", "RMARY1", "RMARY2", "RMOB01", "RMOB02", "RMNR1", "RMUD31", "RMUD32", "RMUD33", "RNATV1", "RNATV2", "RPRSN", "RSAD1", "RBNP21", "RCLDN1", "RCLDN2", "REDW21", "REDW22", "RABI22", "RABI3", "RBCH11", "RBCH12", "RBCH21", "RJCK2",
    };

    public static bool CountsForGoldRush(string code) => GoldRushCodes.Contains(code);
}
