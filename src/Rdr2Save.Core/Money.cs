using System.Buffers.Binary;

namespace Rdr2Save.Core;

/// <summary>The wallet holds 64-bit cents. The game mirrors it in CAREER_CASH up to the signed 32-bit limit.</summary>
public static class Money
{
    static readonly uint CareerCash = Hashing.Joaat("CAREER_CASH");

    /// <summary>$999,999,999.99, the most the editor writes (the wallet itself is 64-bit).</summary>
    public const long MaxCents = 99_999_999_999;

    static (InventoryItem stack, int? stat) Locate(SaveFile s)
    {
        var stacks = Inventory.Read(s).Where(i => i.Hash == Inventory.CashItem && i.Slot == Inventory.Currency).ToList();
        if (stacks.Count != 1)
            throw new InvalidDataException($"Cash not found exactly once in the inventory ({stacks.Count}).");
        return (stacks[0], Stats.Offset(s, CareerCash));
    }

    public static long GetCents(SaveFile s) => Locate(s).stack.Quantity;

    /// <summary>The CAREER_CASH copy, or null if the save has none.</summary>
    public static long? GetStatCents(SaveFile s) =>
        Locate(s).stat is int o ? BinaryPrimitives.ReadInt32BigEndian(s.Body.AsSpan(o)) : null;

    public static void SetCents(SaveFile s, long cents)
    {
        if (cents < 0 || cents > MaxCents) throw new ArgumentOutOfRangeException(nameof(cents), "Cash must be 0..999,999,999.99 dollars.");
        var (stack, stat) = Locate(s);
        BinaryPrimitives.WriteInt64BigEndian(s.Body.AsSpan(stack.Offset), cents);
        if (stat is int o) BinaryPrimitives.WriteInt32BigEndian(s.Body.AsSpan(o), (int)Math.Min(cents, int.MaxValue));
    }
}
