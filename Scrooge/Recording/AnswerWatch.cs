using System;
using System.Collections.Generic;

namespace Scrooge.Recording;

/// <summary>
/// ONE READ'S MEMORY, for a recording door that emits only changes: tracks what a read last
/// recorded, in which capsule generation, and whether equality is checked by value or by
/// reference-then-content (comparing the serialized JSON against the last recorded payload,
/// because answer records containing lists compare lists by reference). A new capsule
/// advances the generation, so the first read in a Round always records.
///
/// <para>The recording Viewer keeps one per domain; the recording Actor keeps one for its
/// per-frame <c>Busy</c>. <see cref="Seen"/> hands the answer back unchanged, always; a fault
/// while recording goes to the capsule's fault path (<see cref="CapsuleWrites"/>), never to
/// the reader. Thread-safe. Dalamud-free and linked into the tests.</para>
/// </summary>
/// <typeparam name="T">The read's answer.</typeparam>
internal sealed class AnswerWatch<T>
{
  private readonly string _door;
  private readonly string _kind;
  private readonly bool _byValue;
  private readonly Func<T, object?> _shape;
  private readonly object _gate = new();

  private bool _held;
  private long _generation;
  private T _last = default!;
  private byte[] _lastJson = [];

  private AnswerWatch(string door, string kind, bool byValue, Func<T, object?> shape)
  {
    _door = door;
    _kind = kind;
    _byValue = byValue;
    _shape = shape;
  }

  /// <summary>A value read: the same answer is an equal value.</summary>
  internal static AnswerWatch<T> ByValue(string door, string kind) => new(door, kind, byValue: true, answer => answer);

  /// <summary>
  /// A read of records over lists: the same answer is the same object, or one whose recorded
  /// form (<paramref name="shape"/>, the answer itself by default) reads the same.
  /// </summary>
  internal static AnswerWatch<T> ByContent(string door, string kind, Func<T, object?>? shape = null)
    => new(door, kind, byValue: false, shape ?? (answer => answer));

  /// <summary>Records <paramref name="answer"/> when a capsule is open and it changed; hands it back unchanged, always.</summary>
  internal T Seen(T answer, ICapsuleSink sink)
  {
    if (!CapsuleWrites.IsOpen(sink)) return answer;
    try
    {
      lock (_gate) Record(answer, sink);
    }
    catch (Exception ex)
    {
      CapsuleWrites.Fault(sink, ex, _door, _kind);
    }
    return answer;
  }

  private void Record(T answer, ICapsuleSink sink)
  {
    var generation = sink.Generation;
    var known = _held && generation == _generation;
    if (known && (_byValue ? EqualityComparer<T>.Default.Equals(_last, answer) : ReferenceEquals(_last, answer)))
      return;

    var json = CapsuleWrites.Serialize(_shape(answer));
    if (known && json.AsSpan().SequenceEqual(_lastJson))
    {
      _last = answer; // the same content in a new object: the next read of this object is settled by reference
      return;
    }

    if (!sink.Append(_door, _kind, CapsuleWrites.Element(json))) return;
    _held = true;
    _generation = generation;
    _last = answer;
    _lastJson = json;
  }
}
