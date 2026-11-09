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

        var korean = files.TestTerms("ko");
        var english = files.TestTerms("en");

        Assert.NotNull(korean);
        Assert.EndsWith("test-terms.ko.txt", korean, StringComparison.Ordinal);
        Assert.EndsWith("test-terms.en.txt", english, StringComparison.Ordinal);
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
