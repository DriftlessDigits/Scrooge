using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scrooge.Windows;

/// <summary>
/// Floating Scrooge ImGui window that previews the items currently visible in
/// AgentSalvage.ItemList. Lets the player tweak selection before handing off
/// to <see cref="DesynthOrchestrator"/>.
///
/// Opened on demand by DesynthLauncher; closes itself when the user clicks Run
/// or when the SalvageItemSelector addon closes.
/// </summary>
internal sealed partial class DesynthPreviewWindow : Window, IDisposable
{
  private List<DesynthItem> _items = [];
  private bool _confirmModalOpen;
  private List<DesynthItem> _pendingProtected = [];
  private HashSet<(uint ItemId, bool IsHq)> _meltPile = [];
  private Dictionary<(uint ItemId, bool IsHq), DesynthReason> _meltReasons = [];

  public DesynthPreviewWindow()
    : base("Desynth Preview###DesynthPreview", ImGuiWindowFlags.None)
  {
    SizeConstraints = new WindowSizeConstraints
    {
      MinimumSize = new System.Numerics.Vector2(520, 320),
      MaximumSize = new System.Numerics.Vector2(900, 900),
    };
  }

  /// <summary>
  /// Refreshes bag routing and scans <c>AgentSalvage</c> state before opening (or refreshing)
  /// the preview window, unless a deferred <see cref="ScanOnNextFrame"/> is already queued.
  /// </summary>
  public unsafe void OpenAndScan()
  {
    // The wait's scan is already one frame away, over a refresh it just ran: a press
    // landing between its two frames is that scan, not a second one.
    if (_scanPending) return;
    Plugin.Accountant.Refresh();
    ScanAfterRefresh();
  }

  /// <summary>True between the wait's two proceed frames - <see cref="ScanOnNextFrame"/> is hooked.</summary>
  private bool _scanPending;

  /// <summary>
  /// The scan half of <see cref="OpenAndScan"/>: read the salvage list and the bags as
  /// they are NOW and build the preview's rows over the router's last refresh. Split out
  /// so the salvage wait can run the refresh and the scan on two frames (see
  /// <see cref="ScanOnNextFrame"/>); the rows, verdicts and order are the same.
  /// </summary>
  private void ScanAfterRefresh()
  {
    _items = DesynthInventoryScanner.Scan();
    var visible = _items.Count;
    // Append queued Desynth rows currently hidden by the salvage window's category filter so they remain checkable.
    _items.AddRange(DesynthInventoryScanner.ScanHiddenPile(
      Plugin.Accountant.MeltPileVariants(), _items));
    // Log agent list row count, active category, and visible/hidden breakdown on every scan.
    var salvage = Plugin.Game.Salvage;
    Svc.Log.Debug(
      $"[Melt] preview scan: agent list {(salvage == null ? "null" : salvage.Rows.Count.ToString())}"
      + $" (category {(salvage == null ? "?" : salvage.Category.ToString())})"
      + $" -> {visible} visible row(s), {_items.Count - visible} hidden pile row(s)");
    // Inside a Round the Accountant is the host and this window stays down - the scan
    // still happens, because the hosted body reads exactly this list.
    IsOpen = !(Plugin.Accountant.RoundActive || Plugin.Accountant.RoundHeld);
  }

  /// <summary>
  /// Opens the game's desynthesis window if needed, waits for <c>AgentSalvage</c> to populate,
  /// and pre-selects the queued Desynth pile. Reports a <see cref="RunKind.Melt"/> death through
  /// <see cref="RunFlow.ReportDied"/> on failure so an active Round halts cleanly instead of
  /// stalling in the staged state.
  /// </summary>
  public unsafe void OpenSalvageWithPileSelected()
  {
    var alreadyOpen = LiveGame.IsOpen("SalvageItemSelector");
    if (!alreadyOpen)
    {
      if (!LiveActor.ShowSalvage())
      {
        Svc.Chat.PrintError("[Scrooge] Couldn't reach the desynthesis agent.");
        RunFlow.ReportDied(RunKind.Melt, "couldn't reach the desynthesis agent", run: null);
        return;
      }
    }

    // Poll until the addon is ready and AgentSalvage populates rows, scanning as-is at SalvageListCeiling if a filtered category is empty.
    _awaitOpenedAt = Plugin.Clock.UtcDateTime();
    Svc.Framework.Update -= ScanOnNextFrame; // a re-open between the two frames starts over
    _scanPending = false;
    Svc.Framework.Update -= AwaitSalvageList; // defensive: never double-subscribe
    Svc.Framework.Update += AwaitSalvageList;
  }

  /// <summary>How long the window gets to appear before the stage reports a death.</summary>
  private static readonly TimeSpan SalvageOpenGrace = TimeSpan.FromMilliseconds(2000);

  /// <summary>How long a ready-but-empty agent list gets to fill before we scan it as-is.</summary>
  private static readonly TimeSpan SalvageListCeiling = TimeSpan.FromMilliseconds(3000);

  private DateTime _awaitOpenedAt;

  /// <summary>A live wait must not outlive the plugin - the tick would call into a dead window.</summary>
  public void Dispose()
  {
    Svc.Framework.Update -= AwaitSalvageList;
    Svc.Framework.Update -= ScanOnNextFrame;
    _scanPending = false;
  }

  /// <summary>
  /// Framework-tick waiter for <see cref="OpenSalvageWithPileSelected"/>: halts after
  /// <see cref="SalvageOpenGrace"/> if the window fails to open, otherwise refreshes bag routing
  /// once the list populates (or after <see cref="SalvageListCeiling"/>) and schedules
  /// <see cref="ScanOnNextFrame"/> so refresh and scan stay in separate frame budgets.
  /// </summary>
  private unsafe void AwaitSalvageList(Dalamud.Plugin.Services.IFramework _)
  {
    var waited = Plugin.Clock.UtcDateTime() - _awaitOpenedAt;
    var open = LiveGame.IsReady("SalvageItemSelector");
    if (!open)
    {
      if (waited < SalvageOpenGrace) return;
      Svc.Framework.Update -= AwaitSalvageList;
      Svc.Chat.PrintError("[Scrooge] Desynthesis window didn't open - open it manually and retry.");
      RunFlow.ReportDied(RunKind.Melt, "the desynthesis window didn't open", run: null);
      return;
    }

    var populated = Plugin.Game.Salvage is { Rows.Count: > 0 };
    if (!populated && waited < SalvageListCeiling) return;
    Svc.Framework.Update -= AwaitSalvageList;
    if (!populated)
      Svc.Log.Warning($"[Melt] salvage list still empty after {waited.TotalMilliseconds:F0} ms - scanning as-is");
    else
      Svc.Log.Debug($"[Melt] salvage list ready after {waited.TotalMilliseconds:F0} ms");

    Plugin.Accountant.Refresh();
    Svc.Framework.Update -= ScanOnNextFrame; // never hooked twice
    Svc.Framework.Update += ScanOnNextFrame;
    _scanPending = true;
  }

  /// <summary>
  /// The second frame of the wait's proceed: the scan, the pile selection and the
  /// surface raise, once. Asks nothing the wait already answered: a list that emptied or
  /// changed since the frame before is scanned as it stands, which is what the wait has
  /// always done with whatever list it proceeded on (the ceiling scans an empty one
  /// as-is), and a salvage window closed in between is the Draw's auto-close, as before.
  /// </summary>
  private void ScanOnNextFrame(Dalamud.Plugin.Services.IFramework _)
  {
    Svc.Framework.Update -= ScanOnNextFrame;
    _scanPending = false;
    ScanAfterRefresh();
    SelectMeltPile();
    // Round context: the melt step is the host, so raise THAT surface. The press
    // contract B owes is made in the wizard, under the rail that says why.
    if (Plugin.Accountant.RoundActive || Plugin.Accountant.RoundHeld)
      Plugin.Accountant.IsOpen = true;
  }

  /// <summary>Selects exactly the router's Desynth queue (protections excluded) - the same
  /// action as the "Select Desynth Queue" button, callable by the Ledger hop.</summary>
  private void SelectMeltPile()
  {
    _meltPile = Plugin.Accountant.MeltPileVariants();
    _meltReasons = Plugin.Accountant.MeltPileReasons();
    foreach (var it in _items)
      it.Selected = !it.IsProtected && _meltPile.Contains((it.ItemId, it.IsHq));
  }

  public override void Draw()
  {
    // Auto-close if the salvage addon went away.
    unsafe
    {
      if (!LiveGame.IsOpen("SalvageItemSelector"))
      {
        IsOpen = false;
        return;
      }
    }

    // Inside an active/held Round, AccountantWindow hosts this body; standalone draw yields to it.
    if (Plugin.Accountant.RoundActive || Plugin.Accountant.RoundHeld)
    {
      ImGui.TextDisabled("The Round is hosting this list - see the Rounds window's Desynth step.");
      if (ImGui.Button("Open Rounds###toAccountant"))
        Plugin.Accountant.IsOpen = true;
      return;
    }

    DrawBody();
  }

  /// <summary>
  /// Shared preview body hosted inside <see cref="AccountantWindow"/> during the Desynth step
  /// while <c>SalvageItemSelector</c> is open (or over recorded rows in Debug replay).
  /// </summary>
  internal unsafe void DrawHosted()
  {
#if DEBUG
    if (Plugin.Replay is not null) { DrawReplayHosted(); return; }
#endif
    if (!LiveGame.IsOpen("SalvageItemSelector")) return;
    DrawBody();
  }

  private void DrawBody()
  {
    _meltPile = Plugin.Accountant.MeltPileVariants();
    _meltReasons = Plugin.Accountant.MeltPileReasons();

    if (_items.Count == 0)
    {
      if (_meltPile.Count > 0)
      {
        ImGui.TextColored(ScroogeColors.Info,
          $"{_meltPile.Count} queued for desynth (not visible under current filter).");
      }
      ImGui.TextWrapped("No items visible in the desynthesis selector.");
      // Describe controls by window position rather than English UI labels so DE/JA/FR clients match.
      ImGui.TextWrapped("Change the item filter at the top of the game's desynthesis window and reopen this one.");
      return;
    }

    var breakdown = DesynthPreviewPlan.Breakdown(_items, _meltReasons);
    ImGui.TextColored(
      breakdown.Queued > 0 ? ScroogeColors.Info : ScroogeColors.Muted,
      breakdown.HeaderText());
    if (_meltPile.Count > 0 && _items.Any(i => _meltPile.Contains((i.ItemId, i.IsHq))))
    {
      ImGui.SameLine();
      if (ImGui.SmallButton("Select Desynth Queue"))
        SelectMeltPile();
    }

    DrawControlsRow();
    ImGui.Separator();
    DrawTable();
  }

  private void DrawControlsRow()
  {
    int checkedCount = 0;
    int checkedActs = 0;
    int protectedChecked = 0;
    foreach (var it in _items)
    {
      if (!it.Selected) continue;
      checkedCount++;
      checkedActs += Math.Max(1, it.Quantity);
      if (it.IsProtected) protectedChecked++;
    }

    // Stacks have one row but multiple desynth acts; display both counts when they differ.
    ImGui.Text(checkedActs != checkedCount
      ? $"{checkedCount} selected - {checkedActs} desynths"
      : $"{checkedCount} selected");
    if (protectedChecked > 0)
    {
      ImGui.SameLine();
      ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Protected);
      ImGui.Text($"({protectedChecked} protected)");
      ImGui.PopStyleColor();
    }

    if (ImGui.Button("Select Skill-up Eligible"))
    {
      foreach (var it in _items)
        it.Selected = !it.IsProtected && DesynthSkillup.IsSkillupEligible(it.Color);
    }
    ImGui.SameLine();

    if (ImGui.Button("Select All"))
    {
      foreach (var it in _items)
        it.Selected = !it.IsProtected;
    }
    ImGui.SameLine();

    if (ImGui.Button("Deselect All"))
    {
      foreach (var it in _items)
        it.Selected = false;
    }

    ImGui.Separator();

    ImGui.BeginDisabled(checkedCount == 0);
    if (ImGui.Button($"Run Desynth ({checkedActs})"))
      OnRunClicked();
    ImGui.EndDisabled();

    DrawConfirmModal();
  }

  private void OnRunClicked()
  {
    var selected = _items.FindAll(i => i.Selected);
    if (selected.Count == 0) return;

    _pendingProtected = selected.FindAll(i => i.IsProtected);
    if (_pendingProtected.Count > 0)
    {
      _confirmModalOpen = true;
      ImGui.OpenPopup("Confirm protected desynth###DesynthConfirm");
      return;
    }

    StartRun(selected);
  }

  private void DrawConfirmModal()
  {
    if (!_confirmModalOpen) return;

    var center = ImGui.GetMainViewport().GetCenter();
    ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new System.Numerics.Vector2(0.5f, 0.5f));

    if (ImGui.BeginPopupModal("Confirm protected desynth###DesynthConfirm",
        ref _confirmModalOpen, ImGuiWindowFlags.AlwaysAutoResize))
    {
      ImGui.TextWrapped($"You've checked {_pendingProtected.Count} protected items:");
      ImGui.Separator();

      foreach (var it in _pendingProtected)
      {
        string tag = it.IsInGearset ? "[gearset]"
                    : it.IsSpiritbond100 ? "[SB100]"
                    : it.HasMateria ? "[materia]"
                    : "[?]";
        ImGui.BulletText($"{tag}  {Format.Hq(it.Name, it.IsHq)}");
      }

      ImGui.Separator();
      ImGui.TextWrapped("Confirm desynth? These will be destroyed.");

      if (ImGui.Button("Cancel"))
      {
        _confirmModalOpen = false;
        _pendingProtected.Clear();
        ImGui.CloseCurrentPopup();
      }
      ImGui.SameLine();
      if (ImGui.Button("Confirm"))
      {
        _confirmModalOpen = false;
        var selected = _items.FindAll(i => i.Selected);
        _pendingProtected.Clear();
        ImGui.CloseCurrentPopup();
        StartRun(selected);
      }

      ImGui.EndPopup();
    }
  }

  private void StartRun(List<DesynthItem> items)
  {
    // Select All intent: every non-protected item in the scan is checked.
    // Grants the orchestrator permission to auto-continue when the game's
    // truncated agent list repopulates after the queue drains.
    bool allEligibleSelected = _items.TrueForAll(i => i.IsProtected || i.Selected);
    // Dispatch melt execution through AccountantWindow.Choices so choice recording observes it.
    Plugin.Accountant.Choices.Make(new PlayerChoice.RunMelt(items, allEligibleSelected));
    IsOpen = false;
  }

  private static void DrawColorTag(DesynthSkillupColor color)
  {
    var (text, tint) = color switch
    {
      DesynthSkillupColor.Red    => ("Red",    ScroogeColors.TagRed),
      DesynthSkillupColor.Yellow => ("Yellow", ScroogeColors.TagYellow),
      DesynthSkillupColor.Green  => ("Green",  ScroogeColors.TagGreen),
      _                          => ("?",      ScroogeColors.TagGreen),
    };
    ImGui.PushStyleColor(ImGuiCol.Text, tint);
    ImGui.Text(text);
    ImGui.PopStyleColor();
  }

  private static void DrawFlagIcons(DesynthItem item)
  {
    var anyBefore = false;
    static void Sep(ref bool placed)
    {
      if (placed) ImGui.SameLine();
      placed = true;
    }

    if (item.IsInGearset)
    {
      Sep(ref anyBefore);
      ImGui.TextColored(ScroogeColors.TagFlag, "GS");
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("In a saved gearset");
    }
    if (item.IsSpiritbond100)
    {
      Sep(ref anyBefore);
      ImGui.TextColored(ScroogeColors.TagFlag, "SB");
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("Spiritbond 100% - extracting yields materia");
    }
    if (item.HasMateria)
    {
      Sep(ref anyBefore);
      ImGui.TextColored(ScroogeColors.TagFlag, "M");
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("Has equipped materia - desynth destroys it");
    }
    if (item.Hidden)
    {
      Sep(ref anyBefore);
      ImGui.TextColored(ScroogeColors.Protected, "hidden");
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip("Not under the game window's current filter - if checked, "
          + "the run cycles the filter to desynth it, then puts the filter back.");
    }
  }

  private void DrawTable()
  {
    var showFlags = DesynthPreviewPlan.ShowFlagsColumn(_items);
    var cols = showFlags ? 6 : 5;
    if (!ImGui.BeginTable("DesynthItems", cols,
        ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
      return;

    ImGui.TableSetupScrollFreeze(0, 1);
    ImGui.TableSetupColumn("",      ImGuiTableColumnFlags.WidthFixed, 28);
    ImGui.TableSetupColumn("Item",  ImGuiTableColumnFlags.WidthStretch);
    ImGui.TableSetupColumn("Qty",   ImGuiTableColumnFlags.WidthFixed, 38);
    ImGui.TableSetupColumn("Class", ImGuiTableColumnFlags.WidthFixed, 50);
    ImGui.TableSetupColumn("Skill", ImGuiTableColumnFlags.WidthFixed, 52);
    if (showFlags)
      ImGui.TableSetupColumn("Flags", ImGuiTableColumnFlags.WidthFixed, 92);
    ImGui.TableHeadersRow();

    var (checkedIdx, uncheckedIdx) = DesynthPreviewPlan.PartitionIndices(_items);

    foreach (var i in checkedIdx)
      DrawItemRow(i, _items[i], showFlags);

    if (checkedIdx.Count > 0 && uncheckedIdx.Count > 0)
      CountingHouseUi.DrawTableSectionDivider($"Unchecked bag items ({uncheckedIdx.Count})", cols, labelColumn: 1);

    foreach (var i in uncheckedIdx)
      DrawItemRow(i, _items[i], showFlags);

    ImGui.EndTable();
  }

  private void DrawItemRow(int index, DesynthItem item, bool showFlags)
  {
    ImGui.TableNextRow();

    ImGui.TableNextColumn();
    var sel = item.Selected;
    if (ImGui.Checkbox($"##sel_{item.Container}_{item.SlotIndex}_{item.ItemId}_{item.IsHq}_{index}", ref sel))
      item.Selected = sel;

    ImGui.TableNextColumn();
    if (_meltPile.Contains((item.ItemId, item.IsHq)) || item.Selected)
    {
      var reason = _meltPile.Contains((item.ItemId, item.IsHq))
        && _meltReasons.TryGetValue((item.ItemId, item.IsHq), out var r)
          ? r
          : DesynthReason.YourCall;
      var (tag, tint) = reason switch
      {
        DesynthReason.YourCall => ("your call", ScroogeColors.Amber),
        DesynthReason.Skillup => ("skill-up", item.Color == DesynthSkillupColor.Red ? ScroogeColors.TagRed : ScroogeColors.TagYellow),
        _ => ("yield", ScroogeColors.Info),
      };
      ImGui.TextColored(tint, tag);
      if (ImGui.IsItemHovered())
      {
        ImGui.SetTooltip(reason switch
        {
          DesynthReason.YourCall => _meltPile.Contains((item.ItemId, item.IsHq))
            ? "Added to desynth queue by your choice"
            : "Selected for desynth by your choice",
          DesynthReason.Skillup => "Queued for desynth skill-up",
          _ => "Queued for desynth - yield beats other exits",
        });
      }
      ImGui.SameLine();
    }
    ImGui.Text(item.Name);
    CountingHouseUi.DrawHqTag(item.IsHq);

    ImGui.TableNextColumn();
    ImGui.Text(item.Quantity.ToString());

    ImGui.TableNextColumn();
    ImGui.Text(item.ClassAbbrev);

    ImGui.TableNextColumn();
    DrawColorTag(item.Color);

    if (showFlags)
    {
      ImGui.TableNextColumn();
      DrawFlagIcons(item);
    }
  }
}
