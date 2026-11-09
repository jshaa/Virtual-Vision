using System.Net;
using System.Text;
using VirtualVision.Infrastructure.Hosting;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

public sealed class UpdateCheckerTests
{
    private sealed class Feed(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static ProductInfo Build(string version, string? url = "https://updates.example.com/virtualvision.json") =>
        new(version, null, ProductInfo.TestChannel, null, null) { UpdateUrl = url };

    private static Task<UpdateCheck> Check(ProductInfo product, HttpStatusCode status, string body)
    {
        using var http = new HttpClient(new Feed(status, body));
        return UpdateChecker.CheckAsync(http, product);
    }

    [Theory]
    [InlineData("0.1.0-test.12", "0.1.0-test.9", 1)]
    [InlineData("0.1.0-test.9", "0.1.0-test.12", -1)]
    [InlineData("0.2.0-test.1", "0.1.9-test.50", 1)]
    [InlineData("0.1.0", "0.1.0-test.99", 1)]
    [InlineData("0.1.0-test.3", "0.1.0-test.3+abc", 0)]
    [InlineData("1.0.0", "1.0.0", 0)]
    public void Versions_CompareByNumbersThenPreRelease(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(UpdateChecker.Compare(a, b)));
    }

    [Fact]
    public async Task NewerBuild_IsReported_WithItsDownload()
    {
        var result = await Check(Build("0.1.0-test.12"), HttpStatusCode.OK, """{ "latest": "0.1.0-test.20", "download": "https://example.com/get", "notes": "Faster 3D." }""");

        Assert.Equal(UpdateState.Available, result.State);
        Assert.Equal("https://example.com/get", result.Feed!.Download);
        Assert.Contains("0.1.0-test.20", result.Message, StringComparison.Ordinal);
        Assert.Contains("Faster 3D.", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SameOrOlderFeed_IsUpToDate()
    {
        var result = await Check(Build("0.1.0-test.20"), HttpStatusCode.OK, """{ "latest": "0.1.0-test.20", "download": "https://example.com/get" }""");

        Assert.Equal(UpdateState.UpToDate, result.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://insecure.example.com/feed.json")]
    [InlineData("not an address")]
    public async Task WithoutAnHttpsFeed_NothingIsRequested(string? url)
    {
        var handler = new Feed(HttpStatusCode.OK, "{}");
        using var http = new HttpClient(handler);

        var result = await UpdateChecker.CheckAsync(http, Build("0.1.0", url));

        Assert.Equal(UpdateState.NotConfigured, result.State);
        Assert.Null(handler.Requested);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{ "latest": "0.2.0", "download": "http://plain.example.com" }""")]
    [InlineData(HttpStatusCode.OK, """{ "download": "https://example.com" }""")]
    public async Task BadFeeds_AreReported_NotThrown(HttpStatusCode status, string body)
    {
        var result = await Check(Build("0.1.0"), status, body);

        Assert.Equal(UpdateState.Failed, result.State);
    }
}
