#if DEBUG
using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scrooge.Recording;

namespace Scrooge.Replaying;

/// <summary>
/// THE ONE CLOCK, replayed: the Round's recorded time at the replay's
/// position, so "13h ago" reads from the Round, not from the day the replay runs. Before the
/// stream it reads the label's start; it moves only when the replay steps. Debug-only.
/// </summary>
internal sealed class ReplayClock(ReplaySession session) : IClock
{
  /// <inheritdoc/>
  public DateTimeOffset UtcNow => DateTimeOffset.FromUnixTimeMilliseconds(session.UtcMs);

  /// <inheritdoc/>
  public long NowMs => session.Ms;

  /// <inheritdoc/>
  /// <remarks>Due on the Round's steady milliseconds; the session completes it as it steps past.</remarks>
  public Task Delay(TimeSpan delay, CancellationToken token) => session.Waits.Wait(session.Ms, delay, token);
}

/// <summary>
/// THE DICE, replayed: each roll is the next recorded roll, in order. A roll
/// asked in another shape than recorded (a range against a plain roll, another bound) is named
/// as a divergence and still answers the recorded roll while it fits the range asked; a roll
/// that cannot fit, or none left, stops the replay. Debug-only.
/// </summary>
internal sealed class ReplayDice(ReplaySession session) : IDice
{
  /// <inheritdoc/>
  public int Next(int maxExclusive) => Roll(0, maxExclusive, $"Next({maxExclusive})", RecordingDice.RollKind);

  /// <inheritdoc/>
  public int Next(int minInclusive, int maxExclusive)
    => Roll(minInclusive, maxExclusive, $"Next({minInclusive}, {maxExclusive})", RecordingDice.RollRangeKind);

  private int Roll(int min, int max, string asked, string kind)
  {
    var record = session.Take(RecordingDice.Door, _ => true, $"for a roll, {asked}");
    var p = record.Payload;
    var rolled = p.GetProperty("rolled").GetInt32();
    var recordedMax = p.GetProperty("max").GetInt32();
    var recordedMin = p.TryGetProperty("min", out var m) ? m.GetInt32() : 0;
    if (record.Kind != kind || recordedMin != min || recordedMax != max)
    {
      var recorded = record.Kind == RecordingDice.RollKind ? $"Next({recordedMax})" : $"Next({recordedMin}, {recordedMax})";
      if (rolled < min || rolled >= max)
        throw session.Stop(RecordingDice.Door, $"for a roll, {asked}; the next recorded roll was {recorded} = {rolled}, outside it");
      session.Diverged($"record {record.Seq}: the dice were asked {asked}; the Round asked {recorded} (answered its {rolled})");
    }
    return rolled;
  }
}

/// <summary>
/// THE NETWORK, replayed: a request for a url is answered immediately with the
/// next recorded reply for that url, or its recorded failure rethrown; a url the capsule never
/// recorded stops the replay. On the Bench the real network is cut, so these are the only
/// answers. Debug-only.
///
/// <para><b>A batch is a set</b>: a url that asks for a list of item ids (a
/// Universalis batch, <c>/api/v2/55/13114,13718,13712</c>) is the same question in any order. The
/// fetchers draw a batch from a hash set, whose order follows its history of adds and removes,
/// not anything the reply depends on (replay matches the set of requested ids rather than the
/// order requested). The ids themselves must match; a batch with another member stops.</para>
///
/// <para><b>Asked late is still answered</b>: a reply the Round got before the
/// replay's position that no replayed request has taken answers the same question asked now. The
/// fetches follow what the windows draw (a Review row requests its item's stats when drawn), and
/// the capsule records the player's presses, not every frame they looked at; the decision log
/// names the record that answered.</para>
/// </summary>
internal sealed class ReplayNetwork(ReplaySession session) : INetwork
{
  /// <inheritdoc/>
  public Task<NetworkReply> GetAsync(string url, CancellationToken token)
  {
    var asked = SameQuestion(url);
    var record = session.Take(RecordingNetwork.Door, r => SameQuestion(r.Payload.GetProperty("url").GetString() ?? "") == asked, $"for {url}", lookBack: true);
    Answered?.Invoke(url, record);
    var p = record.Payload;
    if (record.Kind == RecordingNetwork.FailureKind)
      return Task.FromException<NetworkReply>(new HttpRequestException(
        $"{p.GetProperty("type").GetString()}: {p.GetProperty("message").GetString()} (recorded failure, record {record.Seq})"));
    return Task.FromResult(p.GetProperty("reply").Deserialize<NetworkReply>(CapsuleWrites.Json)!);
  }

  /// <summary>Raised with each request the replay answers (the url asked, the recorded reply), before the reply is handed back; stepped replay logs it.</summary>
  internal event Action<string, CapsuleRecord>? Answered;

  /// <summary>
  /// A url as the question it asks: every path segment that is a comma-separated list of numbers
  /// (a batch of item ids) put in number order; the rest, the query included, exactly as written.
  /// </summary>
  internal static string SameQuestion(string url)
  {
    var query = url.IndexOf('?');
    var path = query < 0 ? url : url[..query];
    var segments = path.Split('/');
    for (var i = 0; i < segments.Length; i++)
    {
      var ids = segments[i].Split(',');
      if (ids.Length > 1 && ids.All(id => id.Length > 0 && id.All(char.IsAsciiDigit)))
        segments[i] = string.Join(',', ids.Select(ulong.Parse).Order());
    }
    return string.Join('/', segments) + (query < 0 ? "" : url[query..]);
  }
}
#endif
