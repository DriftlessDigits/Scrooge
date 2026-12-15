namespace Scrooge;

/// <summary>
/// One sale in a retainer's sale history as the game hands it over (the retainer-history hook,
/// <c>RetainerHistoryHook</c>), plain: the item, its quality, the stack's quantity, the TOTAL gil
/// the stack sold for (the game's field is named a unit price, but it is the stack's total), the
/// server's sale second, the buyer, and whether it sold from a mannequin. The hook turns each
/// game struct into one of these before anything reads it, so the recorder
/// (<c>Recording.SaleHistoryRecorder</c>) writes, and a replay hands back, exactly what
/// <c>GilTracker.ProcessSaleHistory</c> reads. Dalamud-free so the recorder links into the tests
/// with it.
/// </summary>
internal readonly record struct SaleHistoryEntry(uint ItemId, bool IsHq, uint Quantity, uint TotalGil, uint SoldAt, string Buyer, bool Mannequin);
