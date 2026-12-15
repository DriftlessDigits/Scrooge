using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Scrooge.Recording;

/// <summary>
/// WHERE THE RECORDING DOORS WRITE: the capsule of the Round underway, as a door sees it. Live
/// it is <c>Plugin.Recorder</c> (<c>RoundRecorder</c>); tests pass the doors a
/// <see cref="CapsuleSlot"/> holding a real capsule or a custom sink. A door checks
/// <see cref="IsOpen"/> first and does nothing more when it is false.
/// </summary>
internal interface ICapsuleSink
{
  /// <summary>Whether a capsule is open and taking records - the doors' one cheap check.</summary>
  bool IsOpen { get; }

  /// <summary>
  /// Changes every time a capsule begins, so a door that records only what changed knows to
  /// forget what it last recorded: the first read in a Round always records.
  /// </summary>
  long Generation { get; }

  /// <summary>Appends one record; answers whether it was written (false with no capsule open).</summary>
  bool Append(string door, string kind, object? payload);

  /// <summary>
  /// A record that could not be made (its payload would not serialize): the capsule's own
  /// fault path - logged, the stream closed, every later record refused.
  /// </summary>
  void Fault(Exception error, string door, string kind);
}

/// <summary>
/// The one place the open capsule is held: the capsule of the Round underway, or none, and
/// the generation that changes with every begin. <c>RoundRecorder</c> holds one and answers
/// the doors through it; the tests hold one over a real capsule. Thread-safe: the doors read
/// it from the framework thread, tasks and network threads.
/// </summary>
internal sealed class CapsuleSlot : ICapsuleSink
{
  private readonly object _gate = new();
  private Capsule? _current;
  private long _generation;

  /// <summary>
  /// Holds <paramref name="capsule"/> (null holds none) as the open capsule, closing the one
  /// it replaces, and moves the generation on: whatever a door last recorded belongs to the
  /// capsule before.
  /// </summary>
  internal void Hold(Capsule? capsule)
  {
    lock (_gate)
    {
      if (!ReferenceEquals(_current, capsule)) _current?.Close();
      Volatile.Write(ref _current, capsule);
      Interlocked.Increment(ref _generation);
    }
  }

  /// <summary>
  /// THE BEGIN: closes whatever was held, begins the capsule <paramref name="request"/> asks for
  /// (<see cref="Capsule.Begin"/>: fresh, or continued after a reload), holds it, and then -
  /// with one open - runs <paramref name="recordOpening"/> to capture what the game holds as the
  /// Round begins (<see cref="OpeningState"/>). It runs AFTER the hold: the hold advances the
  /// generation, so every door's watch belongs to the new capsule and records the opening read as
  /// its first. With recording off or a failed begin, nothing is held and opening reads never run.
  /// </summary>
  internal void Begin(CapsuleRequest request, Action recordOpening)
  {
    Close();
    Hold(Capsule.Begin(request));
    if (IsOpen) recordOpening();
  }

  /// <summary>Closes the open capsule, if any, and holds none.</summary>
  internal void Close()
  {
    lock (_gate)
    {
      _current?.Close();
      Volatile.Write(ref _current, null);
    }
  }

  /// <summary>
  /// The Round ended: the open capsule, if any, takes its <c>round-end</c> record and closes,
  /// and none is held. <see cref="Close"/> is the stop with no end (the plugin's dispose).
  /// </summary>
  internal void End()
  {
    lock (_gate)
    {
      _current?.End();
      Volatile.Write(ref _current, null);
    }
  }

  /// <inheritdoc/>
  public bool IsOpen => Volatile.Read(ref _current) is { IsOpen: true };

  /// <summary>
  /// Whether a capsule is held at all: open, or faulted and closed while its Round is still
  /// underway (it ends or closes with the Round). A saved copy waits until none is held.
  /// </summary>
  internal bool Holds => Volatile.Read(ref _current) is not null;

  /// <inheritdoc/>
  public long Generation => Interlocked.Read(ref _generation);

  /// <inheritdoc/>
  public bool Append(string door, string kind, object? payload)
    => Volatile.Read(ref _current)?.Append(door, kind, payload) ?? false;

  /// <inheritdoc/>
  public void Fault(Exception error, string door, string kind)
    => Volatile.Read(ref _current)?.Refuse(error, door, kind);

  /// <summary>
  /// The settings were saved: the open capsule, if any, records them again when they differ
  /// from the last it recorded (see <see cref="Capsule.RecordSettings"/>). Answers whether a
  /// record was written.
  /// </summary>
  internal bool RecordSettings(string settingsJson)
    => Volatile.Read(ref _current)?.RecordSettings(settingsJson) ?? false;

  /// <summary>
  /// A stage completed: the open capsule, if any, writes the run log as it stands (see
  /// <see cref="Capsule.RecordRunLog"/>). Answers whether it was written; with none open the run
  /// log is never asked for.
  /// </summary>
  internal bool RecordRunLog() => Volatile.Read(ref _current)?.RecordRunLog() ?? false;
}

/// <summary>
/// The recording doors' shared write: one serializer for every payload, and the fault rule -
/// a sink that throws, or a payload that will not serialize, never reaches the caller of the
/// door. The fault goes to the sink's own fault path (<see cref="ICapsuleSink.Fault"/>).
/// </summary>
internal static class CapsuleWrites
{
  /// <summary>What a sink's open check is called when it throws: the fault names it with the capsule's door.</summary>
  internal const string IsOpenCheck = "is-open";

  /// <summary>
  /// THE CAPSULE'S ONE SERIALIZER: how every record's payload is written (the doors', the
  /// choices', the completions' and the capsule's own) and, indented, the label. camelCase
  /// names; public fields included (a <c>Vector3</c> position is three fields); NaN or
  /// infinity written as named literals rather than refused - a float the game held is a
  /// fact to keep; and every enum written as its NAME, never its number. A capsule may be
  /// replayed long after it was recorded: a reordered enum would turn a number into the
  /// wrong value silently, where a renamed one fails loud on read.
  /// </summary>
  internal static readonly JsonSerializerOptions Json = new()
  {
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    IncludeFields = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    Converters = { new JsonStringEnumConverter() },
  };

  /// <summary>Whether <paramref name="sink"/> is taking records; a sink whose check throws is not.</summary>
  internal static bool IsOpen(ICapsuleSink sink)
  {
    try
    {
      return sink.IsOpen;
    }
    catch (Exception ex)
    {
      Fault(sink, ex, Capsule.CapsuleDoor, IsOpenCheck);
      return false;
    }
  }

  /// <summary>The payload's JSON, written the doors' way (<see cref="Json"/>).</summary>
  internal static byte[] Serialize(object? payload)
    => JsonSerializer.SerializeToUtf8Bytes(payload, payload?.GetType() ?? typeof(object), Json);

  /// <summary>Serialized JSON as the element the capsule writes verbatim.</summary>
  internal static JsonElement Element(byte[] json) => JsonSerializer.Deserialize<JsonElement>(json);

  /// <summary>
  /// Writes one record when a capsule is open: the payload serialized the doors' way and
  /// appended. Never throws; a fault goes to the sink's fault path.
  /// </summary>
  internal static void Write(ICapsuleSink sink, string door, string kind, object? payload)
    => Write(sink, door, kind, () => payload);

  /// <summary>
  /// Writes one record whose payload is built by <paramref name="payload"/> - a shape that can
  /// itself fail (a choice kind with no saved shape). Building, serializing and appending all
  /// sit inside the fault rule: never throws, a fault goes to the sink's fault path.
  /// </summary>
  internal static void Write(ICapsuleSink sink, string door, string kind, Func<object?> payload)
  {
    try
    {
      sink.Append(door, kind, Element(Serialize(payload())));
    }
    catch (Exception ex)
    {
      Fault(sink, ex, door, kind);
    }
  }

  /// <summary>
  /// The sink a recorder is built with, refused when null: the recorders are built once, at
  /// the plugin's load, over <c>Plugin.Recorder</c>, and one built before it (the statics
  /// reordered) would otherwise record nothing and say nothing. A load that fails is loud.
  /// </summary>
  /// <param name="sink">The sink handed to the recorder.</param>
  /// <param name="recorder">The recorder being built, for the message.</param>
  /// <exception cref="ArgumentNullException">No sink.</exception>
  internal static ICapsuleSink Require(ICapsuleSink? sink, string recorder)
    => sink ?? throw new ArgumentNullException(nameof(sink),
      $"{recorder} was built with no capsule sink - is Plugin.Recorder built after it? The recorder is built first, so every recording door can hold it.");

  /// <summary>
  /// Hands a fault to the sink's fault path. A sink whose fault path throws as well has no
  /// voice left to report through; the answer the caller gets stands either way.
  /// </summary>
  internal static void Fault(ICapsuleSink sink, Exception error, string door, string kind)
  {
    try
    {
      sink.Fault(error, door, kind);
    }
    catch
    {
      // The sink is broken through and through; the door's answer is unchanged.
    }
  }
}
