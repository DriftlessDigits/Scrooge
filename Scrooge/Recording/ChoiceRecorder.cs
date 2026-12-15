using System;

namespace Scrooge.Recording;

/// <summary>
/// THE PLAYER'S CHOICES, RECORDED: the choice point's listener (<see cref="ChoicePoint.Made"/>)
/// that writes every <see cref="PlayerChoice"/> into the Round's capsule - door <c>choice</c>,
/// kind <c>made</c> - BEFORE the choice applies, so a recording holds the choice even when its
/// apply throws.
///
/// <para><b>The saved shape</b> (<see cref="SavedShape"/>): a plain object naming the kind
/// (<c>choice</c>, the record's type name) and then each of its fields, one property per
/// field. A field that is a live object is saved as its board key, not the object: the
/// standing item a verb is staged on or withdrawn from (<see cref="PlayerChoice.StageVerb"/>,
/// <see cref="PlayerChoice.UnstageVerb"/>) are saved as their <see cref="BoardKeys.Listed(PricingItem)"/>
/// lane key. The applier still receives the objects - the staging dictionary is keyed by the item's
/// reference. A melt's rows are plain values and are saved whole. A kind with no arm here
/// fails loud into the capsule's fault path, never into the press.</para>
///
/// <para>Live it listens on <c>Plugin.Accountant.Choices</c>, hooked once in the Accountant
/// window's constructor, over <c>Plugin.Recorder</c>. With no capsule open it records nothing
/// after one check; a fault while recording goes to the capsule's fault path
/// (<see cref="CapsuleWrites"/>), never to the press. Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class ChoiceRecorder
{
  /// <summary>The door the choices' records come through.</summary>
  internal const string Door = "choice";

  /// <summary>The one kind a choice record has: a choice was made. The payload names which.</summary>
  internal const string Kind = "made";

  private readonly ICapsuleSink _sink;

  /// <summary>A recorder writing into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal ChoiceRecorder(ICapsuleSink sink) => _sink = CapsuleWrites.Require(sink, nameof(ChoiceRecorder));

  /// <summary>Records one choice, when a capsule is open. Never throws: a kind with no saved shape is a fault.</summary>
  internal void Hear(PlayerChoice choice)
  {
    if (CapsuleWrites.IsOpen(_sink)) CapsuleWrites.Write(_sink, Door, Kind, () => SavedShape(choice));
  }

  /// <summary>
  /// The plain form a choice is saved in: <c>choice</c> (the kind's type name), then one
  /// property per field, a live object replaced by its board key.
  /// </summary>
  /// <exception cref="ArgumentOutOfRangeException">A kind with no saved shape here.</exception>
  internal static object SavedShape(PlayerChoice choice)
  {
    var name = choice.GetType().Name;
    return choice switch
    {
      PlayerChoice.StartRound c => new { choice = name, mode = c.Mode },
      PlayerChoice.FireStage c => new { choice = name, stage = c.Stage },
      PlayerChoice.CommitHinge => new { choice = name },
      PlayerChoice.PauseRound => new { choice = name },
      PlayerChoice.ResumeRound => new { choice = name },
      PlayerChoice.ReLook => new { choice = name },
      PlayerChoice.EndRound => new { choice = name },
      PlayerChoice.DismissReport => new { choice = name },
      PlayerChoice.Travel c => new { choice = name, closeTheBell = c.CloseTheBell },
      PlayerChoice.RuleRow c => new { choice = name, rowKey = c.RowKey, exit = c.Exit },
      PlayerChoice.Hold c => new { choice = name, rowKey = c.RowKey },
      PlayerChoice.StageVerb c => new { choice = name, rowKey = BoardKeys.Listed(c.Item), action = c.Action, call = c.Call },
      PlayerChoice.UnstageVerb c => new { choice = name, rowKey = BoardKeys.Listed(c.Item) },
      PlayerChoice.DismissStanding c => new { choice = name, rowKey = c.RowKey },
      PlayerChoice.SetItemRule c => new { choice = name, itemId = c.ItemId, isHq = c.IsHq, ban = c.Ban },
      PlayerChoice.CancelPinch => new { choice = name },
      PlayerChoice.RunMelt c => new { choice = name, items = c.Items, allEligibleSelected = c.AllEligibleSelected },
      _ => throw new ArgumentOutOfRangeException(nameof(choice), choice,
        $"No saved shape for the player choice {name} - every PlayerChoice kind needs an arm in ChoiceRecorder.SavedShape."),
    };
  }
}
