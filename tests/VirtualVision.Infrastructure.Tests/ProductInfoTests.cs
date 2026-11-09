using VirtualVision.Infrastructure.Hosting;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

public sealed class ProductInfoTests
{
    [Fact]
    public void TestBuild_ReadsVersionCommitChannelAndDates()
    {
        var info = ProductInfo.Parse("0.1.0-test.12+c22aa06c5758524c232d5a4a9a7b5597026b275f", new Dictionary<string, string>
        {
            ["VvChannel"] = "test",
            ["VvBuildDate"] = "2026-11-09",
            ["VvTestExpires"] = "2027-02-07",
        });

        Assert.Equal("0.1.0-test.12", info.Version);
        Assert.Equal("c22aa06", info.ShortCommit);
        Assert.Equal("0.1.0-test.12 (c22aa06)", info.DisplayVersion);
        Assert.True(info.IsTestBuild);
        Assert.Equal(new DateOnly(2026, 11, 9), info.BuildDate);
        Assert.Equal(new DateOnly(2027, 2, 7), info.TestExpires);
    }

    [Fact]
    public void MissingOrDamagedStamp_FallsBackWithoutFailing()
    {
        var info = ProductInfo.Parse("0.1.0", new Dictionary<string, string> { ["VvTestExpires"] = "not a date" });

        Assert.Equal("0.1.0", info.DisplayVersion);
        Assert.Null(info.Commit);
        Assert.Equal(ProductInfo.DevChannel, info.Channel);
        Assert.False(info.IsTestBuild);
        Assert.Null(info.TestExpires);
    }

    [Fact]
    public void LocalBuild_IsDevChannel_WithCommit_AndNoDates()
    {
        var info = ProductInfo.Current;

        Assert.Equal(ProductInfo.DevChannel, info.Channel);
        Assert.StartsWith("0.1.0-dev.", info.Version, StringComparison.Ordinal);
        Assert.Null(info.BuildDate);
        Assert.Null(info.TestExpires);
    }
}
