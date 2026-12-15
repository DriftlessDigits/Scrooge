using System.Collections.Generic;
using Xunit;

namespace Scrooge.Tests;

public class DesynthPreviewPlanTests
{
  private static DesynthItem Row(uint id, string name, bool selected = false,
    bool isHq = false, bool hidden = false, bool gearset = false, bool sb100 = false, bool materia = false)
    => new()
    {
      ItemId = id,
      Name = name,
      Quantity = 1,
      IsHq = isHq,
      ClassAbbrev = "ARM",
      ItemLevel = 640,
      Color = DesynthSkillupColor.Green,
      Selected = selected,
      Hidden = hidden,
      IsInGearset = gearset,
      IsSpiritbond100 = sb100,
      HasMateria = materia,
    };

  [Fact]
  public void PartitionIndices_PlacesAllCheckedFirst_ThenUnchecked_InOriginalOrder()
  {
    var items = new List<DesynthItem>
    {
      Row(1, "Unchecked A", selected: false),
      Row(2, "Checked 1", selected: true),
      Row(3, "Unchecked B", selected: false),
      Row(4, "Checked 2", selected: true),
      Row(5, "Unchecked C", selected: false),
    };

    var (chk, unchk) = DesynthPreviewPlan.PartitionIndices(items);

    Assert.Equal([1, 3], chk);
    Assert.Equal([0, 2, 4], unchk);
  }

  [Fact]
  public void Breakdown_SummarizesYieldSkillupsAndYourCallHonestly()
  {
    var items = new List<DesynthItem>();
    var reasons = new Dictionary<(uint, bool), DesynthReason>();

    for (uint i = 1; i <= 19; i++)
    {
      items.Add(Row(i, $"Yield {i}", selected: true));
      reasons[(i, false)] = DesynthReason.Yield;
    }
    for (uint i = 20; i <= 26; i++)
    {
      items.Add(Row(i, $"Skillup {i}", selected: true));
      reasons[(i, false)] = DesynthReason.Skillup;
    }
    items.Add(Row(27, "Override By Player", selected: true));
    reasons[(27, false)] = DesynthReason.YourCall;

    // Unchecked item should not be counted in queued breakdown
    items.Add(Row(28, "Unchecked Item", selected: false));
    reasons[(28, false)] = DesynthReason.Yield;

    var breakdown = DesynthPreviewPlan.Breakdown(items, reasons);

    Assert.Equal(27, breakdown.Queued);
    Assert.Equal(19, breakdown.Yield);
    Assert.Equal(7, breakdown.Skillup);
    Assert.Equal(1, breakdown.YourCall);
    Assert.Equal("27 queued for desynth: 19 yield, 7 skill-ups, 1 your call", breakdown.HeaderText());
  }

  [Fact]
  public void Breakdown_ManuallyCheckedItemNotInRouterQueue_CountsAsYourCall()
  {
    var items = new List<DesynthItem>
    {
      Row(1, "Checked Manually", selected: true),
    };
    var breakdown = DesynthPreviewPlan.Breakdown(items, new Dictionary<(uint, bool), DesynthReason>());

    Assert.Equal(1, breakdown.Queued);
    Assert.Equal(1, breakdown.YourCall);
    Assert.Equal("1 queued for desynth: 1 your call", breakdown.HeaderText());
  }

  [Fact]
  public void Breakdown_SingularSkillup_UsesSingularWord()
  {
    var items = new List<DesynthItem> { Row(1, "Skillup", selected: true) };
    var reasons = new Dictionary<(uint, bool), DesynthReason> { [(1, false)] = DesynthReason.Skillup };

    var breakdown = DesynthPreviewPlan.Breakdown(items, reasons);
    Assert.Equal("1 queued for desynth: 1 skill-up", breakdown.HeaderText());
  }

  [Fact]
  public void Breakdown_WhenNoneChecked_SaysZeroQueued()
  {
    var items = new List<DesynthItem> { Row(1, "Unchecked", selected: false) };
    var breakdown = DesynthPreviewPlan.Breakdown(items, new Dictionary<(uint, bool), DesynthReason>());
    Assert.Equal("0 queued for desynth", breakdown.HeaderText());
  }

  [Fact]
  public void ShowFlagsColumn_FalseWhenNoRowHasProtectedOrHiddenFlag()
  {
    var items = new List<DesynthItem>
    {
      Row(1, "Plain A", selected: true),
      Row(2, "Plain B", selected: false),
    };
    Assert.False(DesynthPreviewPlan.ShowFlagsColumn(items));
  }

  [Fact]
  public void ShowFlagsColumn_TrueWhenAnyRowIsProtectedOrHidden()
  {
    Assert.True(DesynthPreviewPlan.ShowFlagsColumn([Row(1, "Hidden", hidden: true)]));
    Assert.True(DesynthPreviewPlan.ShowFlagsColumn([Row(1, "Gearset", gearset: true)]));
    Assert.True(DesynthPreviewPlan.ShowFlagsColumn([Row(1, "SB100", sb100: true)]));
    Assert.True(DesynthPreviewPlan.ShowFlagsColumn([Row(1, "Materia", materia: true)]));
  }
}
