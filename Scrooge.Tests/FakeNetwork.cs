namespace Scrooge.Tests;

/// <summary>
/// The network, served from recorded replies: a test maps each url to the raw reply it
/// answers, and the fake keeps every url it was asked for. A url with no reply throws -
/// a test never parses an invented answer. One instance per test.
/// </summary>
internal sealed class FakeNetwork : INetwork
{
  private readonly Dictionary<string, NetworkReply> _replies = new(StringComparer.Ordinal);

  /// <summary>Every url asked for, in order.</summary>
  internal List<string> Asked { get; } = [];

  /// <summary>Serves <paramref name="reply"/> for <paramref name="url"/>.</summary>
  internal FakeNetwork Serve(string url, NetworkReply reply)
  {
    _replies[url] = reply;
    return this;
  }

  /// <summary>A recorded body from <c>Fixtures/</c>, as the live transport would hand it over.</summary>
  internal static NetworkReply Recorded(int status, string? reason, string fixture)
    => new(status, reason, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)));

  /// <inheritdoc/>
  public Task<NetworkReply> GetAsync(string url, CancellationToken token)
  {
    Asked.Add(url);
    return _replies.TryGetValue(url, out var reply)
      ? Task.FromResult(reply)
      : throw new InvalidOperationException($"The fake network has no recorded reply for {url}.");
  }
}
