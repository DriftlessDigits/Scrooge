using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Scrooge;

/// <summary>
/// One reply off the network, raw: the HTTP status, its reason phrase, and the body text,
/// before anything parses it. This is what a recording keeps and a replay serves.
/// </summary>
/// <param name="StatusCode">The HTTP status code.</param>
/// <param name="ReasonPhrase">The status's reason phrase as the response reported it (the server's, or the standard one when the server sent none).</param>
/// <param name="Body">The body, decoded as text; empty on a non-success status (the live transport never reads it).</param>
internal sealed record NetworkReply(int StatusCode, string? ReasonPhrase, string Body)
{
  /// <summary>Whether the status is a success (2xx), the rule <see cref="HttpResponseMessage.IsSuccessStatusCode"/> applies.</summary>
  internal bool IsSuccess => StatusCode is >= 200 and <= 299;

  /// <summary>
  /// Throws on a non-success status exactly as <see cref="HttpResponseMessage.EnsureSuccessStatusCode"/>
  /// does on the live response (same exception type, status and message), so a failed
  /// fetch logs and backs off as it always did.
  /// </summary>
  internal void EnsureSuccess()
  {
    if (IsSuccess)
      return;
    using var response = new HttpResponseMessage((HttpStatusCode)StatusCode) { ReasonPhrase = ReasonPhrase };
    response.EnsureSuccessStatusCode();
  }
}

/// <summary>
/// THE NETWORK: every web call the plugin makes goes through here - today that is the
/// Universalis client's two fetches. Held by <c>Scrooge.Tests/OrderRuleTests</c>, which
/// fails on an HTTP client or web call anywhere else.
///
/// <para>Why one transport: a Round replayed out of game only agrees with itself if every
/// data-center reply it decided on came through one point a recording can keep and a
/// replay can serve. The live plugin owns one <see cref="HttpNetwork"/>
/// (behind the recording network at <c>Plugin.Network</c>, <c>Recording/RecordingNetwork.cs</c>,
/// which keeps each reply raw); test-linked code never reaches it and takes the network as an
/// argument. The shape is one call per request, so a recorder can wrap any
/// implementation and keep each reply raw.</para>
///
/// <para>Dalamud-free and linked into the tests.</para>
/// </summary>
internal interface INetwork
{
  /// <summary>GETs <paramref name="url"/> and answers the raw reply; throws on a transport failure (no reply at all) or cancellation.</summary>
  Task<NetworkReply> GetAsync(string url, CancellationToken token);
}

/// <summary>
/// The live network: ONE <see cref="HttpClient"/> with a 20 s timeout and the
/// "Scrooge-DalamudPlugin" user agent, exactly the client the Universalis consumer
/// owned before the network door existed.
/// </summary>
internal sealed class HttpNetwork : INetwork
{
  private readonly HttpClient _http = CreateClient();

  private static HttpClient CreateClient()
  {
    var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Scrooge-DalamudPlugin");
    return client;
  }

  /// <inheritdoc/>
  public async Task<NetworkReply> GetAsync(string url, CancellationToken token)
  {
    // Only a success decodes its body, exactly as the consumer read it before the door:
    // a 404 or a failure answers on its status alone, so its body is never touched.
    using var response = await _http.GetAsync(url, token).ConfigureAwait(false);
    var body = response.IsSuccessStatusCode
      ? await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)
      : "";
    return new NetworkReply((int)response.StatusCode, response.ReasonPhrase, body);
  }
}
