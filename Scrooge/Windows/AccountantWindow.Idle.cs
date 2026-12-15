using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// THE IDLE SCREEN AND THE DASHBOARD'S STRIP - the two surfaces a player reads when no
/// Round is walking. One is the pre-flight checklist the Round's own window opens on; the
/// other is the world's readouts on the gil dashboard, plus a door.
///
/// <para>They share <see cref="DrawDashboardReadouts"/> deliberately: the plan line and
/// the fit check are only as good as the read they were scored against, and the age of
/// that read is the first thing worth knowing before a press. One implementation, so the
/// two screens cannot date the same board differently.</para>
/// </summary>
internal sealed partial class AccountantWindow
{
  /// <summary>Draws the dashboard header readout strip and optional Open Rounds door button.</summary>
  internal void DrawDashboardStrip(bool includeButton = true)
  {
    var deck = DashboardDeck();
    if (!includeButton)
    {
      DrawDashboardReadoutsAndStatus(deck);
      return;
    }

    if (ImGui.GetContentRegionAvail().X >= 520f && ImGui.BeginTable("##DashStrip", 2, ImGuiTableFlags.SizingStretchProp))
    {
      ImGui.TableSetupColumn("Readouts", ImGuiTableColumnFlags.WidthStretch, 1f);
      ImGui.TableSetupColumn("Door", ImGuiTableColumnFlags.WidthFixed, 145f);
      ImGui.TableNextRow();

      ImGui.TableNextColumn();
      DrawDashboardReadoutsAndStatus(deck);

      ImGui.TableNextColumn();
      DrawDashboardRoundButton(fillWidth: true);

      ImGui.EndTable();
      return;
    }

    DrawDashboardReadoutsAndStatus(deck);
    DrawDashboardRoundButton(fillWidth: false);
  }

  private void DrawDashboardReadoutsAndStatus(DeckState deck)
  {
    DrawDashboardReadouts(deck);

    // The errand's own state, in one line, because a dashboard that said nothing
    // about a Round already underway would be the reader's blind spot. It STATES; the
    // Resume it might tempt is on the wizard, with the halt it answers.
    if (_conductor.Plan.Active)
      ImGui.TextColored(ScroogeColors.Amber,
        _conductor.Plan.Halted ? "A Round is holding." : "A Round is underway.");
  }

  /// <summary>Draws the Open Rounds button on the dashboard header.</summary>
  internal void DrawDashboardRoundButton(bool fillWidth = false)
  {
    var size = fillWidth ? new Vector2(-1, 0) : Vector2.Zero;
    if (ImGui.Button($"{AccountantPlan.DoorLabel(_conductor.Plan.Active)}###roundDoor", size))
      Plugin.OpenRoundDoor();
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip(_conductor.Plan.Active
        ? "Opens your active Round to show progress and next steps."
        : "Opens the Rounds window to check bag scope and start a Round. Nothing starts until you press Start Round.");
  }

  /// <summary>
  /// Draws stacked world-readout lines shared by the dashboard strip and Idle front door:
  /// scan clocks on line 1, routing operands (venture stock, seal discount, protected holds)
  /// on line 2, and separate wrapped advisories for Universalis queue status and fleet capacity.
  /// </summary>
  private void DrawDashboardReadouts(DeckState deck)
  {
    // Line 1: last-read disclaimer and scan-ripeness clocks (last bell scan and recon cache freshness).
    ImGui.Text("prices as of your last read");
    ImGui.SameLine();
    ImGui.TextDisabled($"({RipenessSensors.HeaderClocks(_cache.LastFullScanAt, Plugin.Clock.UnixSeconds(), _cache.ReconLastBankedAt, _cache.ReconBankedCount)})");

    // Line 2: routing operands currently governing bag verdicts.

    // Show protected hold count only when nonzero.
    var heldCount = _cache.Items.Count(i => i.Verdict.Exit == RoutingExit.Hold);

    // When the seal curve discounts GC values, replace the plain stock line with the discounted warning.
    var sealsBit = _cache.VentureStock is not null && _cache.SealRate.Discounted;
    var started = false;

    if (_cache.VentureStock is int stock)
    {
      var stockLine = IdlePlan.VentureStockLine(stock, sealsBit, _cache.SealRate.Factor);
      if (!sealsBit)
      {
        // Undiscounted: display raw venture token stock.
        ImGui.TextWrapped(stockLine);
        started = true;
      }
      else
      {
        // Discounted: show the effective seal-to-gil rate in the tooltip without reciting curve bounds.
        ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Amber);
        ImGui.TextWrapped(stockLine);
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
          ImGui.SetTooltip(
            $"{_cache.SealRate.EffectiveRate:0.##} gil/seal this round instead of {_cache.SealRate.BaseRate}, so desynth wins more rows.");
        started = true;
      }
    }

    if (heldCount > 0)
    {
      if (started) ImGui.SameLine();
      ImGui.TextDisabled($"{(started ? "- " : "")}{heldCount} held");
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip("Protected gear (gearset, 100% spiritbond, or melded). Skipped automatically.");
    }

    // Report active Universalis lookups or retry backoff on its own wrapped line.
    var statPending = UniversalisStats.PendingCount;
    var histPending = UniversalisHistory.PendingCount;
    var uniPending = statPending + histPending;
    if (uniPending > 0)
    {
      var backoff = Math.Max(UniversalisStats.BackoffRemainingSeconds, UniversalisHistory.BackoffRemainingSeconds);
      var noun = uniPending == 1 ? "lookup" : "lookups";
      ImGui.PushStyleColor(ImGuiCol.Text, backoff > 0 ? ScroogeColors.Warning : ScroogeColors.Amber);
      ImGui.TextWrapped(backoff > 0
        ? $"Universalis not answering - {uniPending} {noun} held, retry in {Durations.Clock(backoff)}"
        : $"checking market data - {uniPending} {noun} out");
      ImGui.PopStyleColor();
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip(
          $"Universalis lookups queued: {statPending} world stats (velocity/recency), {histPending} DC sale history."
          + "\nOne item may need both lookups across bags, active listings, and slow movers."
          + (backoff > 0 ? "\nThe last request failed; the queue will retry after the back-off." : ""));
    }

    // Fleet sell-slot advisory informs without blocking Round launch.
    var obsAge = FleetCapacity.ObservedAtUnix > 0
      ? Plugin.Clock.UnixSeconds() - FleetCapacity.ObservedAtUnix
      : (long?)null;
    if (FleetCapacity.Advisory(deck.Bell.ListCount, FleetCapacity.FreeSlots, obsAge) is { } capacity)
    {
      ImGui.PushStyleColor(ImGuiCol.Text, capacity.Tight ? ScroogeColors.Amber : ScroogeColors.Muted);
      ImGui.TextWrapped(capacity.Text);
      ImGui.PopStyleColor();
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip("Free sell slots across your retainers from the last check. If queued listings exceed free slots, Scrooge lists what fits.");
    }
  }

  private string _frontDoorFilter = "";

  /// <summary>
  /// Icon IDs for live bag inventory veils while the Hawk Wares front door is open:
  /// green = included in <see cref="RoundScope"/>, amber = Always Vendor.
  /// Served from <see cref="BoardCache"/> without per-frame sheet or bag scans.
  /// </summary>
  internal (HashSet<int> Included, HashSet<int> Vendor) GetInventoryVeilIconIds()
    => _cache.InventoryVeilIcons(_conductor.Scope);

  /// <summary>
  /// Idle Round front door: readouts, Hawk Wares bag checklist with per-Round
  /// skips, overall remaining estimate, and the two launch modes (Start Round
  /// and Reprice Listings).
  /// </summary>
  private void DrawLaunchPreview(DeckState deck, int standingCount, bool hideLastRoundFooter = false)
  {
    DrawDashboardReadouts(deck);
    ImGui.Separator();

    if (IdlePlan.RetiredRoundLine(_conductor.RetiredStaleRound,
          Plugin.Configuration.RoundStalenessCeilingHours) is { Length: > 0 } retired)
    {
      ImGui.PushStyleColor(ImGuiCol.Text, ScroogeColors.Amber);
      ImGui.TextWrapped(retired);
      ImGui.PopStyleColor();
      ImGui.Separator();
    }

    DrawHawkFrontDoor();

    var armed = RoundPlan.Order.Count(deck.HasWork);
    var turnInOnly = armed == 1 && deck.HasWork(RoundStage.TurnIn);
    var wallet = Plugin.Game.CompanySeals();
    var walletFull = wallet is { Current: var cur, Max: var cap } && cap > 0 && cur >= cap;
    var launch = LaunchControl.Assess(armed, turnInOnly, walletFull);
    var canRepriceListings = _cache.HasRetainerScan || _cache.Listed.Count > 0 || standingCount > 0;

    ImGui.Spacing();
    if (IdlePlan.EstimatedRoundLine(launch.CanFire, deck.EstRoundMs) is { Length: > 0 } estLine)
    {
      ImGui.TextDisabled(estLine);
      ImGui.SameLine();
      ImGui.TextDisabled("|");
      ImGui.SameLine();
    }
    DrawFitLine(deck.Fit);

    ImGui.Spacing();
    ImGui.BeginDisabled(!launch.CanFire);
    ImGui.PushStyleColor(ImGuiCol.Button, ScroogeColors.CardActiveBorder);
    if (ImGui.Button("Start Round###roundStart"))
      _choices.Make(new PlayerChoice.StartRound(RoundMode.FullRound));
    ImGui.PopStyleColor();
    ImGui.EndDisabled();
    if (launch.CanFire && ImGui.IsItemHovered())
      ImGui.SetTooltip("Full Round: Listings -> Bag Scan -> Review -> Desynth -> Retainers -> GC Turn-in. Unchecked items are skipped for this Round only.");

    ImGui.SameLine();
    ImGui.BeginDisabled(!canRepriceListings);
    if (ImGui.Button("Reprice Listings###repriceStart"))
      _choices.Make(new PlayerChoice.StartRound(RoundMode.RepriceListings));
    ImGui.EndDisabled();
    if (canRepriceListings && ImGui.IsItemHovered())
      ImGui.SetTooltip("Check standing listings -> Review any flagged listings -> update Retainers if needed.");

    if (!launch.CanFire)
    {
      ImGui.SameLine();
      ImGui.TextDisabled(launch.Companion);
      if (launch.Block == LaunchBlock.SealWalletFull && ImGui.IsItemHovered())
        ImGui.SetTooltip("GC Turn-in is the only remaining work and your seal wallet is full. Spend some seals, then Start Round.");
    }

    if (!hideLastRoundFooter)
    {
      var localNow = Plugin.Clock.UtcNow.ToLocalTime();
      if (IdlePlan.LastRoundLine(Plugin.Configuration.LastRound,
            localNow, localNow.Offset) is { Length: > 0 } last)
      {
        ImGui.Separator();
        ImGui.TextDisabled(last);
        if (ImGui.IsItemHovered())
          ImGui.SetTooltip("Summary from your last completed Round.");
      }
    }
  }

  /// <summary>
  /// Hawk Wares front-door checklist styled on Counting House cards:
  /// filters all bag items Scrooge considers (listable items + routable gear),
  /// manages per-Round inclusions via <see cref="RoundScope"/>, and lets the
  /// player ban variants inline.
  /// </summary>
  private void DrawHawkFrontDoor()
  {
    var allRows = _cache.FrontDoorRows;
    var scope = _conductor.Scope;

    var selectedCount = 0;
    var vendorCount = 0;
    var marketSelectedCount = 0;
    foreach (var row in allRows)
    {
      if (row.IsAlwaysVendor)
      {
        vendorCount++;
        continue;
      }
      if (scope.IsIncluded(row.ItemId, row.IsHq, row.HasPullIntent))
      {
        selectedCount++;
        if (row.IsListable) marketSelectedCount++;
      }
    }

    var badgeText = vendorCount > 0
      ? $"{selectedCount} selected (+ {vendorCount} vendor)"
      : $"{selectedCount} selected";
    var badgeColor = vendorCount > 0 ? ScroogeColors.Amber : ScroogeColors.Earned;

    var filter = _frontDoorFilter.Trim();
    var visible = filter.Length == 0
      ? allRows
      : allRows.Where(r => r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

    // Reserve bottom rows for ETA/fit note, Start Round / Reprice Listings buttons, and Last Round footer.
    var reservedBottom = ImGui.GetFrameHeightWithSpacing() * 3.8f + ImGui.GetTextLineHeightWithSpacing() * 2.2f;
    var maxCardHeight = Math.Max(130f, ImGui.GetContentRegionAvail().Y - reservedBottom);
    var headerAndToolbarHeight = ImGui.GetFrameHeightWithSpacing() * 3.4f + ImGui.GetStyle().WindowPadding.Y * 2f;
    var emptyBoxHeight = ImGui.GetTextLineHeight() + ImGui.GetStyle().WindowPadding.Y * 2f + 4f;
    float cardHeight;
    if (visible.Count == 0)
    {
      cardHeight = Math.Min(maxCardHeight, headerAndToolbarHeight + emptyBoxHeight + 12f);
    }
    else
    {
      var rowHeight = ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2f;
      var naturalTableHeight = rowHeight * (visible.Count + 1) + 12f;
      cardHeight = Math.Clamp(headerAndToolbarHeight + naturalTableHeight, 180f, maxCardHeight);
    }

    if (CountingHouseUi.BeginScrollCard("##hawkFrontDoorCard", cardHeight))
    {
      CountingHouseUi.DrawCardHeader("Bag Scope - Hawk Wares",
        badge: badgeText, badgeColor: badgeColor);

      // Search + capacity + bulk buttons toolbar.
      var availW = ImGui.GetContentRegionAvail().X;
      ImGui.SetNextItemWidth(Math.Clamp(availW * 0.34f, 130f, 220f));
      ImGui.InputTextWithHint("##hawkFilter", "Filter bag items...", ref _frontDoorFilter, 64);

      if (FleetCapacity.ObservedAtUnix > 0)
      {
        ImGui.SameLine();
        var overCapacity = marketSelectedCount > FleetCapacity.FreeSlots;
        ImGui.TextColored(overCapacity ? ScroogeColors.Spent : ScroogeColors.Muted,
          $"({FleetCapacity.FreeSlots} sell slots)");
      }

      ImGui.SameLine();
      if (ImGui.SmallButton("Select All###hawkAll"))
      {
        scope.Clear();
        _cache.ApplyScopeFilter();
      }
      ImGui.SameLine();
      if (ImGui.SmallButton("Deselect All###hawkNone"))
      {
        foreach (var row in allRows)
          if (!row.IsAlwaysVendor && !row.HasPullIntent)
            scope.Skip(row.ItemId, row.IsHq);
        _cache.ApplyScopeFilter();
      }
      ImGui.SameLine();
      if (ImGui.SmallButton("Refresh###hawkRefresh"))
        RefreshAll();

      ImGui.Spacing();

      if (visible.Count == 0)
      {
        CountingHouseUi.BeginInsetBox("##hawkEmpty", height: emptyBoxHeight);
        ImGui.TextDisabled(allRows.Count == 0
          ? "No routable or listable items currently in your bags."
          : $"No bag items match \"{filter}\".");
        CountingHouseUi.EndInsetBox();
      }
      else
      {
        var tableHeight = Math.Max(100f, ImGui.GetContentRegionAvail().Y);
        var flags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg
          | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;
        if (ImGui.BeginTable("##HawkFrontDoorTable", 6, flags, new Vector2(0, tableHeight)))
        {
          ImGui.TableSetupScrollFreeze(0, 1);
          ImGui.TableSetupColumn("Scope", ImGuiTableColumnFlags.WidthFixed, 46f);
          ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 1f);
          ImGui.TableSetupColumn("Route", ImGuiTableColumnFlags.WidthFixed, 68f);
          ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44f);
          ImGui.TableSetupColumn("Last Sale", ImGuiTableColumnFlags.WidthFixed, 86f);
          ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 42f);
          ImGui.TableHeadersRow();

          for (var i = 0; i < visible.Count; i++)
          {
            var row = visible[i];
            var included = scope.IsIncluded(row.ItemId, row.IsHq, row.HasPullIntent);
            ImGui.TableNextRow();

            // 1. Scope marker + checkbox / Sell indicator
            ImGui.TableNextColumn();
            if (row.IsAlwaysVendor)
            {
              CountingHouseUi.DrawStatusDot(ScroogeColors.Amber, radius: 3.5f);
              ImGui.SameLine(0, 4f);
              ImGui.TextColored(ScroogeColors.Amber, "Sell");
              if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Always Vendor - sold directly at retainer or vendor.");
            }
            else if (row.HasPullIntent)
            {
              CountingHouseUi.DrawStatusDot(ScroogeColors.Earned, radius: 3.5f);
              ImGui.SameLine(0, 4f);
              var locked = true;
              ImGui.BeginDisabled();
              ImGui.Checkbox($"##hawkPull{i}", ref locked);
              ImGui.EndDisabled();
              if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Pulled from a retainer to process this Round (always included).");
            }
            else
            {
              CountingHouseUi.DrawStatusDot(included ? ScroogeColors.Earned : ScroogeColors.Muted, radius: 3.5f, filled: included);
              ImGui.SameLine(0, 4f);
              var check = included;
              if (ImGui.Checkbox($"##hawkScope{i}", ref check))
              {
                scope.SetIncluded(row.ItemId, row.IsHq, check);
                _cache.ApplyScopeFilter();
              }
              if (ImGui.IsItemHovered())
                ImGui.SetTooltip(included
                  ? "Included for this Round. Uncheck to skip across List, Desynth, GC Turn-in, and Vendor."
                  : "Skipped for this Round only. Resets automatically on the next Round.");
            }

            // 2. Item name
            ImGui.TableNextColumn();
            var displayName = Format.Hq(row.Name, row.IsHq);
            if (row.IsAlwaysVendor)
              ImGui.TextColored(ScroogeColors.Amber, displayName);
            else if (!included)
              ImGui.TextDisabled(displayName);
            else
              ImGui.TextUnformatted(displayName);

            // 3. Route hint
            ImGui.TableNextColumn();
            if (row.IsAlwaysVendor)
              ImGui.TextColored(ScroogeColors.Amber, "vendor");
            else
              DrawFrontDoorRouteTag(row.RouteTag);

            // 4. Qty (right-aligned)
            ImGui.TableNextColumn();
            CountingHouseUi.RightAligned(row.Quantity.ToString(), disabled: !included && !row.IsAlwaysVendor);

            // 5. Last Sale (right-aligned)
            ImGui.TableNextColumn();
            if (row.LastSalePrice > 0)
            {
              CountingHouseUi.RightAligned(
                $"{row.LastSalePrice:N0}",
                color: row.LastSaleStale ? ScroogeColors.Amber : null);
            }
            else
            {
              CountingHouseUi.RightAligned("-", disabled: true);
            }

            // 6. Quick Ban
            ImGui.TableNextColumn();
            if (!row.IsAlwaysVendor && !row.HasPullIntent)
            {
              if (ImGui.SmallButton($"Ban##{i}"))
              {
                var banId = ItemVariant.Encode(row.ItemId, row.IsHq);
                Plugin.Configuration.AlwaysVendorItemIds.Remove(banId);
                Plugin.Configuration.BannedItemIds.Add(banId);
                Plugin.Configuration.Save();
                RefreshAll();
              }
            }
          }

          ImGui.EndTable();
        }
      }
    }
    CountingHouseUi.EndScrollCard();
  }

  private static void DrawFrontDoorRouteTag(RouteTagMap.Result tag)
  {
    var (label, color) = tag.Verdict switch
    {
      RouteTagMap.Verdict.Pass => ("list", ScroogeColors.Earned),
      RouteTagMap.Verdict.GateDesynth => ("desynth", ScroogeColors.Amber),
      RouteTagMap.Verdict.GateGc => ("turn-in", ScroogeColors.Warning),
      RouteTagMap.Verdict.GateVendor => ("vendor", ScroogeColors.Muted),
      RouteTagMap.Verdict.Unknown => ("review", ScroogeColors.Muted),
      _ => ("", ScroogeColors.Muted),
    };
    if (label.Length == 0)
    {
      ImGui.TextDisabled("-");
      return;
    }

    ImGui.TextColored(color, label);
    if (ImGui.IsItemHovered())
    {
      if (tag.WinnerScore is long winner)
      {
        var head = tag.RunnerUpScore is long runnerUp
          ? $"{label} {winner:N0} gil, next best {runnerUp:N0}."
          : $"{label} {winner:N0} gil - no other exit had evidence.";
        ImGui.SetTooltip(tag.Reason.Length > 0 ? $"{head}\n{tag.Reason}" : head);
      }
      else if (tag.Reason.Length > 0)
      {
        ImGui.SetTooltip(tag.Reason);
      }
    }
  }
}
