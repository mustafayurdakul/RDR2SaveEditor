namespace Rdr2Save.Core;

/// <summary>Story = main story mission; Side = gang/character mission listed under a chapter in the game's
/// Progress menu; Stranger = Strangers &amp; Freaks; Bounty = bounty hunting; CampRequest = a gang member's camp item
/// request (logged like a mission, never graded); Other = anything else.</summary>
public enum MissionKind { Story, Side, Stranger, Bounty, Other, CampRequest }

/// <param name="Chapter">1-6, 7 = Epilogue 1, 8 = Epilogue 2; null for strangers, bounties and others.</param>
public sealed record MissionInfo(string Code, string Title, MissionKind Kind, int? Chapter);

/// <summary>
/// Mission code -> title/chapter. Saves store joaat(code), which is also the key of the mission's title in the
/// game's text table, so titles are the game's own strings. Data lives in MissionCatalog.Data.cs.
/// Camp item requests have no title of their own; their description text (IRxxxx_D) is used instead.
/// The entry 2F560AFE found in every save after "Eastward Bound" is one of them: joaat("IRPRRB"), Pearson's rabbit.
/// </summary>
public static partial class MissionCatalog
{
    // Built on first use: static initializers in partial-class files run in unspecified order.
    static Dictionary<uint, MissionInfo>? byHash;
    static Dictionary<uint, MissionInfo> ByHash => byHash ??= Build();

    static Dictionary<uint, MissionInfo> Build()
    {
        var d = new Dictionary<uint, MissionInfo>();
        foreach (var (code, title, kind, ch) in Entries) d.TryAdd(Hashing.Joaat(code), new(code, title, kind, ch));
        return d;
    }

    public static MissionInfo? Find(uint hash) => ByHash.GetValueOrDefault(hash);

    public static int Count => ByHash.Count;

    /// <summary>Group order used by the UI: chapters 1-8, then strangers, bounties, camp requests, other.</summary>
    public static int GroupOrder(MissionInfo? info) => info switch
    {
        { Chapter: int c } => c,
        { Kind: MissionKind.Stranger } => 10,
        { Kind: MissionKind.Bounty } => 11,
        { Kind: MissionKind.CampRequest } => 12,
        _ => 13,
    };

    public static string GroupName(int order) => order switch
    {
        1 => "Chapter 1: Colter",
        2 => "Chapter 2: Horseshoe Overlook",
        3 => "Chapter 3: Clemens Point",
        4 => "Chapter 4: Saint Denis",
        5 => "Chapter 5: Guarma",
        6 => "Chapter 6: Beaver Hollow",
        7 => "Epilogue 1: Pronghorn Ranch",
        8 => "Epilogue 2: Beecher's Hope",
        10 => "Strangers & Freaks",
        11 => "Bounty Hunting",
        12 => "Camp Item Requests",
        _ => "Other",
    };
}
