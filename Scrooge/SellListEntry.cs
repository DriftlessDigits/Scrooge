namespace Scrooge;

/// <summary>
/// One row of the open sell list as the window shows it, raw: the icon id (HQ when at
/// least 1,000,000), the item name's SeString text, the stack quantity, the price as
/// the window prints it, and the listing's slot index. The Viewer's sell-list read
/// (<c>LiveGame.ReadSellList</c>) answers it; Dalamud-free so the sell list's recorder
/// (<c>Recording.SellListRecorder</c>) links into the tests with it.
/// </summary>
internal readonly record struct SellListEntry(int IconId, string RawName, int Quantity, string PriceText, int SlotIndex);
