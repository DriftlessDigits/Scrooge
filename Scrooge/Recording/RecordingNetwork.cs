using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scrooge.Recording;

/// <summary>
/// THE NETWORK, RECORDED: an <see cref="INetwork"/> over the real
/// transport that writes every request into the Round's capsule once the transport answers -
/// door <c>network</c>, kind <c>reply</c> (<c>{url, reply}</c>, the raw
/// <see cref="NetworkReply"/>: status code, reason phrase, body) or, when the transport threw,
/// kind <c>failure</c> (<c>{url, type, message}</c>) and the same exception rethrown unchanged.
///
/// <para>Replies arrive on network threads; the capsule's append is thread-safe. Live it is
/// <c>Plugin.Network</c>, installed once over the one <see cref="HttpNetwork"/>. With no capsule
/// open at the request it hands back the transport's own task, after one check. A fault while
/// recording goes to the capsule's fault path (<see cref="CapsuleWrites"/>), never to the
/// caller. Dalamud-free and linked into the tests.</para>
/// </summary>
internal sealed class RecordingNetwork : INetwork
{
  /// <summary>The door the network's records come through.</summary>
  internal const string Door = "network";

  /// <summary>The transport answered: <c>{url, reply}</c>, the raw reply.</summary>
  internal const string ReplyKind = "reply";

  /// <summary>The transport threw: <c>{url, type, message}</c>.</summary>
  internal const string FailureKind = "failure";

  private readonly INetwork _inner;
  private readonly ICapsuleSink _sink;

  /// <summary>The transport <paramref name="inner"/>, recorded into whatever capsule <paramref name="sink"/> holds open.</summary>
  /// <exception cref="ArgumentNullException">No sink (see <see cref="CapsuleWrites.Require"/>).</exception>
  internal RecordingNetwork(INetwork inner, ICapsuleSink sink)
  {
    _inner = inner;
    _sink = CapsuleWrites.Require(sink, nameof(RecordingNetwork));
  }

  /// <inheritdoc/>
  public Task<NetworkReply> GetAsync(string url, CancellationToken token)
    => CapsuleWrites.IsOpen(_sink) ? Recorded(url, token) : _inner.GetAsync(url, token);

  private async Task<NetworkReply> Recorded(string url, CancellationToken token)
  {
    NetworkReply reply;
    try
    {
      reply = await _inner.GetAsync(url, token).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      CapsuleWrites.Write(_sink, Door, FailureKind, new { url, type = ex.GetType().FullName, message = ex.Message });
      throw;
    }
    CapsuleWrites.Write(_sink, Door, ReplyKind, new { url, reply });
    return reply;
  }
}
