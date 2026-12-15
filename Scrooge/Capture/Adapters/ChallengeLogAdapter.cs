namespace Scrooge.Capture.Adapters;

/// <summary>One Challenge Log entry as the sheet lists it: its row, its name, and its reward in the entry's own currency.</summary>
internal readonly record struct ChallengeLogEntry(uint Id, string Name, int Reward);

/// <summary>
/// THE WRITER OF <c>challenge_log</c>: the game's completion line for a Challenge Log entry
/// (<see cref="ChallengeLogLine"/>), claiming the wallet rise its reward pays. The live watch
/// (<c>ChallengeLogWatch</c>) hears <c>Challenge log entry "X" complete!</c>, finds the entry
/// by name on the sheet, and offers it here; the claim books only a rise of exactly the sheet's
/// reward. That number is the reward in the entry's own currency - the Gold Saucer entries pay
/// MGP, not gil - so the wallet is the proof: an MGP entry arms, no gil change matches, and it
/// expires with a debug line, booking nothing.
///
/// <para>Challenge Log completions that fire at the summoning bell or inside reward spans can
/// arrive on either side of the wallet change, or after a span or fallback booking has already
/// landed. Three arrival orders, one booking each:</para>
/// <list type="bullet">
/// <item>Wallet first, outside any span: the change is held, and the line books it through the
/// door (<see cref="ArmedClaim"/>), ahead of the catchall and the bell rule.</item>
/// <item>Wallet first, already booked: a reward span (a FATE, a quest, the duty) booked the
/// change on its frame, or the line lagged past the catchall wait and the door booked it as
/// catchall or a bell transfer; the door reclaims that row as the entry
/// (<see cref="Arbiter.Reclaim"/>).</item>
/// <item>Line first: the entry arms and, signed in ahead of every span, claims the change on
/// its frame.</item>
/// </list>
/// </summary>
internal sealed class ChallengeLogAdapter(Arbiter door, ICaptureLog log)
  : LineAdapter(door, GilSources.ChallengeLog, log)
{
  /// <summary>Earned, the entry's listed reward, named for the entry, carrying its sheet row.</summary>
  internal static Booking BookingFor(ChallengeLogEntry entry, long timestamp) =>
    Booking.Gil(timestamp, "earned", GilSources.ChallengeLog, entry.Reward,
      context: $"challenge log entry {entry.Id}", counterparty: entry.Name);

  /// <summary>
  /// The entry's completion line landed: books its held change through the door, else reclaims
  /// the row that already booked it, else arms. An entry with no listed reward offers nothing
  /// (the one place that is checked), and a reclaim the book refused arms nothing - that gil is booked, and an armed claim could take another
  /// change. Returns the row id when booked or reclaimed now.
  /// </summary>
  internal long? Offer(ChallengeLogEntry entry, long timestamp, long nowMs)
  {
    if (entry.Reward <= 0) return null;
    var booking = BookingFor(entry, timestamp);
    if (Door.Reclaim(booking, nowMs, out var matched) is long id)
    {
      OnBooked?.Invoke(id);
      return id;
    }
    return matched ? null : Offer(booking, nowMs);
  }
}
