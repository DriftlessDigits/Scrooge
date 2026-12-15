using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Scrooge.Recording;

/// <summary>
/// One record of a capsule's stream, as read back: the envelope <see cref="Capsule"/>
/// writes, its payload left as JSON for whoever knows the door and the kind.
/// </summary>
/// <param name="Seq">Its place in the stream, from 1.</param>
/// <param name="UtcMs">The clock's wall time when it was written, unix milliseconds.</param>
/// <param name="Ms">The clock's steady millisecond count when it was written.</param>
/// <param name="Door">The door it came through.</param>
/// <param name="Kind">What it records.</param>
/// <param name="Payload">What the door handed over.</param>
internal sealed record CapsuleRecord(long Seq, long UtcMs, long Ms, string Door, string Kind, JsonElement Payload);

/// <summary>
/// A stream read for its continuation (<see cref="CapsuleReader.ReadForContinuation"/>): the
/// records kept, how many bytes of the stream hold them, and the length of a torn final line
/// that the continuation cuts (0 when the stream ends on a whole record).
/// </summary>
/// <param name="Records">Every whole record, in stream order.</param>
/// <param name="KeptBytes">The stream's length up to the end of the last whole record.</param>
/// <param name="TornBytes">The torn final line's length, cut from the stream; 0 when none.</param>
internal sealed record ContinuedStream(IReadOnlyList<CapsuleRecord> Records, long KeptBytes, long TornBytes);

/// <summary>
/// READS A CAPSULE BACK: its label and its records in stream order. Replay sessions and tests
/// read capsules through this reader rather than reading files directly. Every read fails loud -
/// a missing file, a line that is not an envelope (a blank line included), or an unknown stream
/// format throws, naming the capsule and the line.
///
/// <para>The one exception is the continuation's read (<see cref="ReadForContinuation"/>): a
/// crash mid-write can leave the stream's last line torn, and a reload's continuation cuts
/// that one line rather than refuse the rest of the Round. A bad line anywhere before the
/// last still throws there too.</para>
///
/// <para>The stream is opened shared, so a capsule still being written reads back every
/// record flushed so far. Dalamud-free and linked into the tests.</para>
/// </summary>
internal static class CapsuleReader
{
  /// <summary>Reads the label of the capsule in <paramref name="folder"/>.</summary>
  internal static CapsuleLabel ReadLabel(string folder)
  {
    var path = Path.Combine(folder, Capsule.LabelFile);
    var label = JsonSerializer.Deserialize<CapsuleLabel>(File.ReadAllText(path))
      ?? throw new InvalidDataException($"{path} holds no label");
    if (label.StreamFormat != Capsule.StreamFormat)
      throw new InvalidDataException(
        $"{path} is stream format {label.StreamFormat}; this code reads format {Capsule.StreamFormat}");
    return label;
  }

  /// <summary>Reads every record of the capsule in <paramref name="folder"/>, in stream order. Any line that is not a record throws.</summary>
  internal static IReadOnlyList<CapsuleRecord> ReadRecords(string folder) => Read(folder, cutTornTail: false).Records;

  /// <summary>
  /// Reads the stream of the capsule in <paramref name="folder"/> for its continuation after a
  /// reload: as <see cref="ReadRecords"/>, except that the final line, when it is not a whole
  /// record - it does not parse, or it has no newline (every record is written with its own) -
  /// is reported torn rather than thrown, for the continuation to cut.
  /// </summary>
  internal static ContinuedStream ReadForContinuation(string folder) => Read(folder, cutTornTail: true);

  private static ContinuedStream Read(string folder, bool cutTornTail)
  {
    var path = Path.Combine(folder, Capsule.StreamFile);
    byte[] bytes;
    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
    using (var copy = new MemoryStream())
    {
      file.CopyTo(copy);
      bytes = copy.ToArray();
    }

    var records = new List<CapsuleRecord>();
    var start = 0;
    var lineNumber = 0;
    while (start < bytes.Length)
    {
      lineNumber++;
      var newline = Array.IndexOf(bytes, (byte)'\n', start);
      var end = newline < 0 ? bytes.Length : newline;
      var next = newline < 0 ? bytes.Length : newline + 1;
      var final = next >= bytes.Length;
      try
      {
        if (end == start) throw new InvalidDataException("the line is blank");
        if (cutTornTail && newline < 0) throw new InvalidDataException("the line has no newline");
        records.Add(Parse(new ReadOnlyMemory<byte>(bytes, start, end - start)));
      }
      catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException)
      {
        if (final && cutTornTail)
          return new ContinuedStream(records, KeptBytes: start, TornBytes: bytes.Length - start);
        throw new InvalidDataException($"{path} line {lineNumber} is not a capsule record: {ex.Message}", ex);
      }
      start = next;
    }
    return new ContinuedStream(records, KeptBytes: bytes.Length, TornBytes: 0);
  }

  private static CapsuleRecord Parse(ReadOnlyMemory<byte> line)
  {
    using var doc = JsonDocument.Parse(line);
    var root = doc.RootElement;
    return new CapsuleRecord(
      root.GetProperty("seq").GetInt64(),
      root.GetProperty("utcMs").GetInt64(),
      root.GetProperty("ms").GetInt64(),
      root.GetProperty("door").GetString()!,
      root.GetProperty("kind").GetString()!,
      root.GetProperty("payload").Clone());
  }
}
