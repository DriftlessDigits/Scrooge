using System;

namespace Scrooge.Recording;

/// <summary>
/// THE STAGE COMPLETIONS, RECORDED: a subscriber on the completion hub
/// (<see cref="RunFlow.Completed"/>) that writes every <see cref="RunCompletion"/> into the
/// Round's capsule - door <c>flow</c>, kind <c>completed</c>, payload the completion whole:
/// <c>{kind, outcome, reason, facts: {desynthRunId, itemsProcessed}}</c>.
///
/// <para><b>At the raise, not the report.</b> A report only enqueues; the hub raises
/// <see cref="RunFlow.Completed"/> on the framework tick after it, and that raise is the
/// moment the Round hears the completion. So the record is written there, and its stamp is
/// that tick's clock. Live it is subscribed in <c>Plugin.cs</c> BEFORE every other
/// subscriber, so the completion is on disk before any of its consequences run (one of which
/// can end the Round and close the capsule), and unsubscribed in the plugin's dispose.</para>
///
/// <para>With no capsule open it records nothing after one check; a fault while recording goes
/// to the capsule's fault path (<see cref="CapsuleWrites"/>), never to the hub. Dalamud-free and
/// linked into the tests.</para>
/// </summary>
internal sealed class CompletionRecorder
{
  /// <summary>The door the completions' records come through.</summary>
  internal const string Door = "flow";

  /// <summary>The one kind a completion record has: a run's completion was raised.</summary>
  internal const string Kind = "completed";

  private readonly ICapsuleSink _sink;

  /// <summary>A recorder writing into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal CompletionRecorder(ICapsuleSink sink) => _sink = CapsuleWrites.Require(sink, nameof(CompletionRecorder));

  /// <summary>Records one completion as the hub raises it, when a capsule is open. Never throws.</summary>
  internal void Hear(RunCompletion completion)
  {
    if (CapsuleWrites.IsOpen(_sink)) CapsuleWrites.Write(_sink, Door, Kind, completion);
  }
}
