using System.Net;
using System.Net.Http;
using Xunit;

namespace Scrooge.Tests;

/// <summary>
/// THE NETWORK DOOR (round capsule 4): Universalis replies reach the parse raw, through
/// <see cref="INetwork"/>, so a recorded reply served by a fake network parses exactly
/// as the live one did. The bodies are real replies recorded 2026-11-01
/// (<c>Fixtures/universalis-*.json</c>; buyer names stood in, nothing the parse reads
/// touched): world 40 for the stats, the Aether data center for the history, item 35586,
/// item 5, and item 1 (which Universalis cannot resolve). A failed reply carries no body:
/// the live network never reads one.
/// </summary>
public class UniversalisClientTests
{
  private const string StatsMulti = "https://universalis.app/api/v2/40/35586,5,1?listings=0&entries=1";

  /// <summary>A 404 as the live network hands it over: the status and its reason, the body never read.</summary>
  private static readonly NetworkReply NotFound = new(404, "Not Found", "");

  [Fact]
  public async Task AMultiItemStatsReply_ParsesEachItem_ThenTheUnresolvedOnesAsKnownNothing()
  {
    var network = new FakeNetwork().Serve(StatsMulti, FakeNetwork.Recorded(200, "OK", "universalis-stats-multi.json"));

    var stats = await UniversalisClient.FetchAsync(network, 40, [35586, 5, 1], CancellationToken.None);

    Assert.Equal(new[] { StatsMulti }, network.Asked);
    Assert.Equal(new[]
    {
      new UniversalisStat(35586, 0, 0, 1792601417, 1793506944),
      new UniversalisStat(5, 149.85715, 0, 1793455303, 1793509733),
      new UniversalisStat(1, 0, 0, null, null),
    }, stats);
  }

  [Fact]
  public async Task ASingleItemStatsReply_IsTheObjectItself()
  {
    var url = "https://universalis.app/api/v2/40/35586?listings=0&entries=1";
    var network = new FakeNetwork().Serve(url, FakeNetwork.Recorded(200, "OK", "universalis-stats-single.json"));

    var stats = await UniversalisClient.FetchAsync(network, 40, [35586], CancellationToken.None);

    Assert.Equal(new[] { new UniversalisStat(35586, 0, 0, 1792601417, 1793506944) }, stats);
  }

  [Fact]
  public async Task ASingleUnknownItem_404s_AndReadsAsKnownNothing()
  {
    var url = "https://universalis.app/api/v2/40/1?listings=0&entries=1";
    var network = new FakeNetwork().Serve(url, NotFound);

    var stats = await UniversalisClient.FetchAsync(network, 40, [1], CancellationToken.None);

    Assert.Equal(new[] { new UniversalisStat(1, 0, 0, null, null) }, stats);
  }

  [Fact]
  public async Task A404ForABatch_Throws_AsTheLiveResponseDid()
  {
    var url = "https://universalis.app/api/v2/40/1,2?listings=0&entries=1";
    var network = new FakeNetwork().Serve(url, NotFound);

    var ex = await Assert.ThrowsAsync<HttpRequestException>(
      () => UniversalisClient.FetchAsync(network, 40, [1, 2], CancellationToken.None));

    Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
    Assert.Equal("Response status code does not indicate success: 404 (Not Found).", ex.Message);
  }

  [Fact]
  public void AFailedReply_ThrowsTheMessageEnsureSuccessStatusCodeGives()
  {
    // The back-off warning logs the exception's message, so the door must not change it.
    using var live = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { ReasonPhrase = "Service Unavailable" };
    var expected = Assert.Throws<HttpRequestException>(() => live.EnsureSuccessStatusCode());

    var ex = Assert.Throws<HttpRequestException>(
      () => UniversalisClient.ParseStats(new NetworkReply(503, "Service Unavailable", ""), [5, 6]));
    var noReason = Assert.Throws<HttpRequestException>(
      () => UniversalisClient.ParseStats(new NetworkReply(502, null, ""), [5, 6]));

    Assert.Equal(expected.Message, ex.Message);
    Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
    Assert.Equal("Response status code does not indicate success: 502 (Bad Gateway).", noReason.Message);
  }

  [Fact]
  public async Task AMultiItemHistoryReply_ParsesTheSales_ThenTheUnresolvedOnesAsNoData()
  {
    var url = "https://universalis.app/api/v2/history/Aether/35586,1?entriesToReturn=20";
    var network = new FakeNetwork().Serve(url, FakeNetwork.Recorded(200, "OK", "universalis-history-multi.json"));

    var results = await UniversalisClient.FetchHistoryAsync(network, "Aether", [35586, 1], CancellationToken.None);

    Assert.Equal(new[] { url }, network.Asked);
    Assert.Equal(2, results.Count);
    var item = results[0];
    Assert.Equal((35586u, (long?)1793523481, 20), (item.ItemId, item.LastUploadAt, item.Sales.Count));
    Assert.Equal(new LaneSale(1028, 1793489197, false), item.Sales[0]);
    Assert.Equal(new LaneSale(1000, 1793396962, false), item.Sales[1]);
    Assert.Equal((1u, (long?)null, 0), (results[1].ItemId, results[1].LastUploadAt, results[1].Sales.Count));
  }

  [Fact]
  public async Task ASingleUnknownItemsHistory_404s_AndReadsAsNoData()
  {
    var url = "https://universalis.app/api/v2/history/Aether/1?entriesToReturn=20";
    var network = new FakeNetwork().Serve(url, NotFound);

    var results = await UniversalisClient.FetchHistoryAsync(network, "Aether", [1], CancellationToken.None);

    var only = Assert.Single(results);
    Assert.Equal((1u, (long?)null, 0), (only.ItemId, only.LastUploadAt, only.Sales.Count));
  }
}
