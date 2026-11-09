using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

public sealed class TermsGateTests
{
    private const string Terms = "1. Purpose\nTesting only.";

    private static ProductInfo Build(string channel) => new("0.1.0", null, channel, null, null);

    [Fact]
    public void DevBuilds_NeverAsk()
    {
        Assert.False(TermsGate.MustAsk(Build(ProductInfo.DevChannel), Terms, null));
    }

    [Theory]
    [InlineData(ProductInfo.TestChannel)]
    [InlineData("release")]
    public void BuildsGivenToOthers_AskUntilAccepted(string channel)
    {
        Assert.True(TermsGate.MustAsk(Build(channel), Terms, null));
        Assert.False(TermsGate.MustAsk(Build(channel), Terms, TermsGate.Fingerprint(Terms)));
    }

    [Fact]
    public void ChangedTerms_AskAgain()
    {
        var accepted = TermsGate.Fingerprint(Terms);

        Assert.True(TermsGate.MustAsk(Build(ProductInfo.TestChannel), Terms + "\n2. New clause.", accepted));
    }

    [Fact]
    public void LineEndings_DoNotCountAsAChange()
    {
        Assert.Equal(TermsGate.Fingerprint(Terms), TermsGate.Fingerprint(Terms.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n"));
    }

    [Fact]
    public void ShippedTerms_ExistInBothLanguages_AndAreFoundFromTheRepository()
    {
        var files = new ProductFiles(AppContext.BaseDirectory);

        var korean = files.Terms(ProductInfo.TestChannel, "ko");
        var english = files.Terms(ProductInfo.TestChannel, "en");

        Assert.NotNull(korean);
        Assert.EndsWith("test-terms.ko.txt", korean, StringComparison.Ordinal);
        Assert.EndsWith("test-terms.en.txt", english, StringComparison.Ordinal);
    }

    // A release build must never show the test version's terms: until sales terms exist it has none to show.
    [Fact]
    public void ReleaseBuilds_UseTheirOwnTerms_NotTheTestOnes()
    {
        var install = Directory.CreateTempSubdirectory("vv-terms").FullName;
        Directory.CreateDirectory(Path.Combine(install, "legal"));
        File.WriteAllText(Path.Combine(install, "legal", "test-terms.ko.txt"), "test");
        var files = new ProductFiles(install);

        Assert.Null(files.Terms("release", "ko"));

        File.WriteAllText(Path.Combine(install, "legal", "terms.en.txt"), "sale");
        Assert.EndsWith("terms.en.txt", files.Terms("release", "ko"), StringComparison.Ordinal);
        Assert.EndsWith("test-terms.ko.txt", files.Terms(ProductInfo.TestChannel, "ko"), StringComparison.Ordinal);
    }

    [Fact]
    public void Documents_FallBackToTheOtherLanguage()
    {
        var install = Directory.CreateTempSubdirectory("vv-files").FullName;
        Directory.CreateDirectory(Path.Combine(install, "docs", "ko"));
        File.WriteAllText(Path.Combine(install, "docs", "ko", "guide.md"), "ko");

        var found = new ProductFiles(install).Document("guide", "en");

        Assert.Equal(Path.Combine(install, "docs", "ko", "guide.md"), found);
    }
}
