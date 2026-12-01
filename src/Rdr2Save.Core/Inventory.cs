using System.Buffers.Binary;

namespace Rdr2Save.Core;

public enum ItemKind { Ammo, Consumable, Provision, Document, Tool, Cash, Other }

/// <param name="Offset">Body offset of the stack’s quantity field.</param>
/// <param name="Id">The game's id for this stack; it differs between playthroughs.</param>
/// <param name="Parent">Id of the container the stack is in (0 for top level).</param>
/// <param name="Slot">Where it sits, e.g. SLOTID_SATCHEL, SLOTID_TRAPPER_BANK.</param>
public sealed record InventoryItem(int Offset, ulong Id, ulong Parent, uint Hash, uint Slot, long Quantity)
{
    public ItemCatalog.Item? Info => ItemCatalog.Find(Hash);
    public string Name => Info?.Name ?? $"{Hash:X8}";
    /// <summary>The game's display name, or the internal name when the game has none.</summary>
    public string Title => Info?.Text ?? Name;

    public ItemKind Kind => Name switch
    {
        var n when n.StartsWith("AMMO_") => ItemKind.Ammo,
        var n when n.StartsWith("CONSUMABLE_") => ItemKind.Consumable,
        var n when n.StartsWith("PROVISION_") => ItemKind.Provision,
        var n when n.StartsWith("DOCUMENT_") => ItemKind.Document,
        var n when n.StartsWith("KIT_") || n.StartsWith("UPGRADE_") => ItemKind.Tool,
        "CURRENCY_CASH" => ItemKind.Cash,
        _ => ItemKind.Other,
    };

    /// <summary>Stacks whose count means something: ammo, food and tonics, materials. Not documents, tools or cash.</summary>
    public bool CountEditable => Kind is ItemKind.Ammo or ItemKind.Consumable or ItemKind.Provision;
}

/// <summary>
/// Inventory stacks live in the CODE section. Changing a quantity leaves the game's stack IDs and container links intact.
/// </summary>
public static class Inventory
{
    const uint EntryStruct = 0x8CE2CF3F, IdField = 0xD8CBE729, ParentField = 0x53385A19, ItemField = 0xF50C1B43,
               SlotField = 0x72F3252E, QuantityField = 0x02B6478E;

    public static readonly uint Satchel = Hashing.Joaat("SLOTID_SATCHEL");
    /// <summary>Pelts and parts you sold to the trapper, kept for crafting his outfits.</summary>
    public static readonly uint TrapperBank = Hashing.Joaat("SLOTID_TRAPPER_BANK");
    /// <summary>Pelts and parts handed to Pearson.</summary>
    public static readonly uint PearsonBank = Hashing.Joaat("SLOTID_PEARSON_BANK");
    public static readonly uint Currency = Hashing.Joaat("SLOTID_CURRENCY");
    public static readonly uint CashItem = Hashing.Joaat("CURRENCY_CASH");

    /// <summary>Largest count the editor writes. The game keeps its own per-item limits on top of this.</summary>
    public const int MaxCount = 9999;

    public static IReadOnlyList<InventoryItem> Read(SaveFile s)
    {
        var pso = new Pso(s.Body, s.Sections[0]);
        int id = pso.FieldOffset(EntryStruct, IdField);
        int parent = pso.FieldOffset(EntryStruct, ParentField);
        int item = pso.FieldOffset(EntryStruct, ItemField);
        int slot = pso.FieldOffset(EntryStruct, SlotField);
        int quantity = pso.FieldOffset(EntryStruct, QuantityField);

        return pso.Instances(EntryStruct).Select(offset => new InventoryItem(
            offset + quantity,
            BinaryPrimitives.ReadUInt64BigEndian(s.Body.AsSpan(offset + id)),
            BinaryPrimitives.ReadUInt64BigEndian(s.Body.AsSpan(offset + parent)),
            BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(offset + item)),
            BinaryPrimitives.ReadUInt32BigEndian(s.Body.AsSpan(offset + slot)),
            BinaryPrimitives.ReadInt64BigEndian(s.Body.AsSpan(offset + quantity)))).ToList();
    }

    /// <summary>Stacks the player can use or sell: satchel contents and what the trapper and Pearson keep.</summary>
    public static IReadOnlyList<InventoryItem> Stacks(SaveFile s) =>
        Read(s).Where(i => (i.Slot == Satchel || i.Slot == TrapperBank || i.Slot == PearsonBank) && i.Kind != ItemKind.Cash).ToList();

    public static void SetQuantity(SaveFile s, InventoryItem item, long count)
    {
        if (!item.CountEditable) throw new InvalidOperationException($"{item.Title}: its count cannot be changed.");
        if (count < 1 || count > MaxCount) throw new ArgumentOutOfRangeException(nameof(count), $"Count must be 1..{MaxCount}.");
        if (BinaryPrimitives.ReadInt64BigEndian(s.Body.AsSpan(item.Offset)) != item.Quantity)
            throw new InvalidOperationException("Inventory entry is stale; read the inventory again.");
        BinaryPrimitives.WriteInt64BigEndian(s.Body.AsSpan(item.Offset), count);
    }
}
