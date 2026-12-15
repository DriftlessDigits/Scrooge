using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;

using Scrooge.Board;
using Scrooge.Rounds;

namespace Scrooge.Windows;

/// <summary>
/// Single choice applier for every Round control surface: every press enters through
/// <see cref="Choices"/> and runs here verbatim.
/// </summary>
internal sealed partial class AccountantWindow
{
  private readonly ChoicePoint _choices;

  internal ChoicePoint Choices => _choices;

  private void ApplyChoice(PlayerChoice choice)
  {
    switch (choice)
    {
      case PlayerChoice.StartRound start:
        _conductor.StartRound(start.Mode);
        break;

      case PlayerChoice.FireStage fire:
        _conductor.FireRoundStage(fire.Stage, FrameDeck());
        break;

      case PlayerChoice.CommitHinge:
        FlushStagedKeepListed();
        _conductor.CommitHinge();
        break;

      case PlayerChoice.PauseRound:
        _conductor.PauseRound();
        break;

      case PlayerChoice.ResumeRound:
        _conductor.ResumeRound();
        break;

      case PlayerChoice.ReLook:
        _conductor.ReLook();
        break;

      case PlayerChoice.EndRound:
        _conductor.CancelRound();
        break;

      case PlayerChoice.DismissReport:
        _conductor.DismissReport();
        break;

      case PlayerChoice.Travel { CloseTheBell: false }:
        FireTurnInPort();
        break;

      case PlayerChoice.Travel { CloseTheBell: true }:
        Plugin.Actor.ClearOccupancyThen("port", FireTurnInPort,
          err => Svc.Chat.PrintError($"[Scrooge] {err}"));
        break;

      case PlayerChoice.RuleRow rule:
        RuleRow(LiveTargetAt(rule.RowKey), rule.RowKey, rule.Exit);
        break;

      case PlayerChoice.Hold hold:
        if (LiveTargetAt(hold.RowKey).Standing is { } heldStanding)
        {
          _actions.Remove(heldStanding.Item);
          _stagedKeepListed.Remove(LaneOf(heldStanding.Item));
        }
        break;

      case PlayerChoice.StageVerb stage:
        _stagedKeepListed.Remove(LaneOf(stage.Item));
        _actions[stage.Item] = new StagedVerb(stage.Action, CallClassOf(stage.Item));
        Answered(stage.Item);
        RecordStandingSignal(stage.Item, stage.Call, stage.Action);
        break;

      case PlayerChoice.UnstageVerb unstage:
        _actions.Remove(unstage.Item);
        break;

      case PlayerChoice.DismissStanding dismiss:
        ToggleKeepListed(LiveTargetAt(dismiss.RowKey).Standing
          ?? throw new InvalidOperationException(
            $"Keep Listed pressed on {dismiss.RowKey}, which is not a standing listing."));
        break;

      case PlayerChoice.SetItemRule itemRule:
        ApplyItemRule(itemRule.ItemId, itemRule.IsHq, itemRule.Ban);
        break;

      case PlayerChoice.CancelPinch:
        Plugin.PinchHost.CancelPinchRun("you cancelled it at the button");
        break;

      case PlayerChoice.RunMelt melt:
        Plugin.Actor.StartMelt([.. melt.Items], melt.AllEligibleSelected);
        break;

      default:
        throw new ArgumentOutOfRangeException(nameof(choice), choice,
          "No applier for this player choice - every PlayerChoice kind needs an arm here.");
    }
  }

  private DeckState FrameDeck()
    => _conductor.Deck ?? throw new InvalidOperationException(
      "A stage was fired with no deck published - the fire button draws only over a derived deck.");

  private LiveReviewTarget LiveTargetAt(string key)
    => _liveByKey.TryGetValue(key, out var target) ? target
      : throw new InvalidOperationException(
        $"A press named Review row {key}, which this frame's Review board does not hold.");

  private static void FireTurnInPort()
  {
    if (PortOrchestrator.Destination() is not { } dest)
    {
      Svc.Chat.PrintError("[Scrooge] Can't port - expected a Grand Company to port to, but you haven't joined one.");
      return;
    }
    Plugin.Actor.Travel(dest);
  }

  private void RuleRow(LiveReviewTarget target, string rowKey, RoutingExit exit)
  {
    if (!target.Doors.Has(exit)) return;

    if (target.Routed is { } item)
    {
      if (item.FromPullIntent && exit != item.Pile)
      {
        item.FromPullIntent = false;
        _cache.ConsumePullIntent(item.ItemId, item.IsHq);
      }
      RecordRoutedSignal(item, exit);
      item.Pile = exit;
      item.PlayerOverrode = exit != target.PrePickExit;
      return;
    }

    if (target.Standing is { } standing)
    {
      var action = ReviewExits.StandingActionOf(exit);
      if (action == StandingAction.None) return;
      if (action == StandingAction.Reprice && standing.Item.Result == PricingResult.BelowFloor)
        return;
      _stagedKeepListed.Remove(LaneOf(standing.Item));
      _actions[standing.Item] = new StagedVerb(action, CallClassOf(standing.Item));
      Answered(standing.Item);
      RecordStandingSignal(standing.Item, CallClassOf(standing.Item), action);
    }
  }

  private void ApplyItemRule(uint itemId, bool isHq, bool ban)
  {
    _cache.ConsumePullIntent(itemId, isHq);
    var variantId = ItemVariant.Encode(itemId, isHq);
    if (ban)
    {
      Plugin.Configuration.AlwaysVendorItemIds.Remove(variantId);
      Plugin.Configuration.BannedItemIds.Add(variantId);
    }
    else
    {
      Plugin.Configuration.BannedItemIds.Remove(variantId);
      Plugin.Configuration.AlwaysVendorItemIds.Add(variantId);
    }
    Plugin.Configuration.Save();
    RefreshAll();
  }

  private void DismissRow(InboxRow row)
  {
    BookContestVerdict(row.Item, StandingAction.None, dismissed: true);

    if (row.IsFresh)
    {
      _standingItems.Remove(row.Item);
      _actions.Remove(row.Item);
    }
    else
    {
      _signals.MarkFlagDismissed(row.Flag!.Id);
      RefreshHeldFlags();
    }
    RecordStandingSignal(row.Item, CallClassOf(row.Item), StandingAction.None);
  }

  private void ToggleKeepListed(InboxRow row)
  {
    var lane = LaneOf(row.Item);
    if (_stagedKeepListed.Remove(lane))
      return;

    _stagedKeepListed.Add(lane);
    _actions.Remove(row.Item);
    Answered(row.Item);
  }

  private void FlushStagedKeepListed()
  {
    if (_stagedKeepListed.Count == 0) return;
    var lanesToDismiss = new HashSet<(uint ItemId, bool IsHq, string RetainerName)>(_stagedKeepListed);
    _stagedKeepListed.Clear();

    foreach (var row in BuildStandingRows())
    {
      if (!lanesToDismiss.Contains(LaneOf(row.Item))) continue;
      if (_actions.ContainsKey(row.Item)) continue;
      DismissRow(row);
    }
  }
}
