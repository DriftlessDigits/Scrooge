namespace Scrooge.Board;

/// <summary>One routed inventory item (bag gear); <see cref="Pile"/> tracks player overrides.</summary>
internal sealed class RoutedItem
{
  public uint ItemId { get; init; }
  public string Name { get; init; } = "";
  public bool IsHq { get; init; }
  public int Ilvl { get; init; }
  public int Quantity { get; init; }
  /// <summary>The bag container numeric type ID (Dalamud-free so the row links into tests).</summary>
  public uint Container { get; init; }
  public int SlotIndex { get; init; }
  public int LastSalePrice { get; init; }
  /// <summary>DC-scope community median (Universalis history). 0 = none.</summary>
  public long CommunityMedian { get; init; }
  /// <summary>DC settled sales backing that median.</summary>
  public int CommunitySampleCount { get; init; }
  /// <summary>Home-world velocity (units/day). Null = no trusted data.</summary>
  public double? MarketVelocity { get; init; }
  /// <summary>True when the market write fell back to community sales.</summary>
  public bool CommunityFallback { get; init; }
  /// <summary>The router's original call - immutable; overrides move <see cref="Pile"/>, not this.</summary>
  public RoutingVerdict Verdict { get; init; }
  /// <summary>Current routing exit (starts at Scrooge's highest legal exit; updated by score-cell overrides).</summary>
  public RoutingExit Pile { get; set; }
  /// <summary>True when the player explicitly overrode this item away from Scrooge's pre-pick in the current Review.</summary>
  public bool PlayerOverrode { get; set; }
  /// <summary>True when <see cref="Pile"/> comes from an open pull intent rather than routing or a Review override.</summary>
  public bool FromPullIntent { get; set; }
  public bool OverrideRecorded { get; set; }
  /// <summary>Read-only context from the most recent historical override in storage, never auto-applied.</summary>
  public PastRuling? PastRuling { get; init; }
  /// <summary>The skillup color priced into the Desynth score (null = not skillup-eligible).</summary>
  public DesynthSkillupColor? SkillupColor { get; init; }
  /// <summary>Which legal exits exist for this item.</summary>
  public ExitDoors Doors { get; init; } = ExitDoors.AllOpen;
  /// <summary>Expert Delivery seals for one of these, null when GC won't take it.</summary>
  public int? SealValue { get; init; }
  /// <summary>What the Desynth score represents (Measured, Prior estimate, Skillup peg, or None).</summary>
  public MeltGrade MeltGrade => Verdict.Scores?.MeltGrade ?? MeltGrade.None;
}

/// <summary>One standing listing row in Review: either from this Round's pinch run or a persisted held flag.</summary>
internal sealed record InboxRow(PricingItem Item, StandingFlag? Flag)
{
  /// <summary>True when this row came from the current pinch pass rather than an older persisted flag.</summary>
  public bool IsFresh => Flag is null;
}
