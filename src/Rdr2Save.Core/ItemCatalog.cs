namespace Rdr2Save.Core;

/// <summary>
/// Item hash -> internal name and in-game display name. Saves store joaat(name), which is also the key of the item's
/// name in the game's text table, so display names are the game's own. Data lives in ItemCatalog.Data.cs.
/// </summary>
public static partial class ItemCatalog
{
    public sealed record Item(string Name, string? Text);

    // Built on first use: static initializers in partial-class files run in unspecified order.
    static Dictionary<uint, Item>? byHash;
    static Dictionary<uint, Item> ByHash => byHash ??= Build();

    static Dictionary<uint, Item> Build()
    {
        var d = new Dictionary<uint, Item>();
        foreach (var (name, text) in Entries) d.TryAdd(Hashing.Joaat(name), new(name, string.IsNullOrWhiteSpace(text) ? null : text));
        return d;
    }

    public static Item? Find(uint hash) => ByHash.GetValueOrDefault(hash);

    public static int Count => ByHash.Count;
}
