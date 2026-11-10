using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>What the free edition allows, and what a license adds, in builds for sale.</summary>
public sealed class EditionTests
{
    private const string Machine = "machine-a";
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 0, 0, 0, TimeSpan.Zero);
    private static readonly (string PrivateKeyPem, string PublicKeyPem) Keys = SignedLicenseService.GenerateKeyPair();

    private static ProductInfo Build(string channel) =>
        new("0.2.0", "abcdef1234", channel, new DateOnly(2026, 11, 1), null) { PurchaseUrl = "https://example.test/buy" };

    private static string Absent() => Path.Combine(Directory.CreateTempSubdirectory("vv-edition").FullName, "absent.vvlic");

    private static string Write(LicensePayload payload)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("vv-edition").FullName, "license.vvlic");
        File.WriteAllText(path, SignedLicenseService.Issue(payload, Keys.PrivateKeyPem));
        return path;
    }

    private static ProductEdition Edition(ProductInfo product, string licensePath) =>
        ProductEdition.For(product, new SignedLicenseService(licensePath, Keys.PublicKeyPem, Machine, Now, LicensePolicies.For(product), product.BuildDate));

    private static LicensePayload Pro() => new()
    {
        Licensee = "ACME",
        Edition = "Pro",
        Features = [.. ProductFeatures.All],
        MachineId = Machine,
        UpdatesUntilUtc = new DateTimeOffset(2027, 11, 1, 0, 0, 0, TimeSpan.Zero),
    };

    [Fact]
    public void SoldBuild_WithoutLicense_IsTheFreeEdition()
    {
        var edition = Edition(Build(ProductInfo.ReleaseChannel), Absent());

        Assert.True(edition.IsFree);
        Assert.Equal("무료판", edition.Name);
        Assert.Equal(ProductEdition.FreeMaxDevices, edition.MaxDevices);
        Assert.Equal(ProductEdition.FreeMaxExternalPrograms, edition.MaxExternalPrograms);
        Assert.True(edition.Allows(ProductFeatures.Simulation));
        Assert.True(edition.Allows(ProductFeatures.ExternalPrograms));
        Assert.True(edition.Allows(ProductFeatures.CadImport));
        Assert.False(edition.Allows(ProductFeatures.Headless));
        Assert.False(edition.Allows(ProductFeatures.MxComponent));
        Assert.Null(edition.LicenseProblem);
    }

    [Fact]
    public void FreeEdition_RunsTheSamplesSize_AndSaysWhereToBuyBeyondIt()
    {
        var edition = Edition(Build(ProductInfo.ReleaseChannel), Absent());

        Assert.Null(edition.CheckRun(ProductEdition.FreeMaxDevices));
        var refused = edition.CheckRun(ProductEdition.FreeMaxDevices + 1);
        Assert.NotNull(refused);
        Assert.Contains("https://example.test/buy", refused, StringComparison.Ordinal);
        Assert.Contains("https://example.test/buy", edition.Check(ProductFeatures.Headless), StringComparison.Ordinal);
    }

    [Fact]
    public void PaidLicense_LiftsTheLimits()
    {
        var edition = Edition(Build(ProductInfo.ReleaseChannel), Write(Pro()));

        Assert.False(edition.IsFree);
        Assert.Equal("Pro", edition.Name);
        Assert.Equal(int.MaxValue, edition.MaxDevices);
        Assert.Equal(int.MaxValue, edition.MaxExternalPrograms);
        Assert.Null(edition.Check(ProductFeatures.Headless));
        Assert.Null(edition.Check(ProductFeatures.MxComponent));
        Assert.Null(edition.CheckRun(500));
        Assert.Contains("2027-11-01", edition.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void LicenseWithSomeFeatures_KeepsTheOtherFreeLimits()
    {
        var payload = Pro();
        payload.Features = [ProductFeatures.Headless];
        var edition = Edition(Build(ProductInfo.ReleaseChannel), Write(payload));

        Assert.Null(edition.Check(ProductFeatures.Headless));
        Assert.Equal(ProductEdition.FreeMaxDevices, edition.MaxDevices);
        Assert.NotNull(edition.Check(ProductFeatures.MxComponent));
    }

    [Fact]
    public void EndedTrial_FallsBackToFree_AndSaysSo()
    {
        var trial = Pro();
        trial.Edition = "Trial";
        trial.ExpiresUtc = Now.AddDays(-1);
        var edition = Edition(Build(ProductInfo.ReleaseChannel), Write(trial));

        Assert.True(edition.IsFree);
        Assert.True(edition.Allows(ProductFeatures.Simulation));
        Assert.False(edition.Allows(ProductFeatures.Headless));
        Assert.Contains("무료판으로 실행합니다", edition.LicenseProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void PerpetualLicense_CoversVersionsBuiltInItsUpdatePeriod_Only()
    {
        var payload = Pro();
        payload.UpdatesUntilUtc = new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero);

        var newer = Edition(Build(ProductInfo.ReleaseChannel), Write(payload));
        var older = Edition(new ProductInfo("0.1.9", null, ProductInfo.ReleaseChannel, new DateOnly(2026, 10, 30), null), Write(payload));

        Assert.True(newer.IsFree);
        Assert.Contains("2026-10-31", newer.LicenseProblem, StringComparison.Ordinal);
        Assert.False(older.IsFree);
        Assert.Null(older.LicenseProblem);
    }

    [Fact]
    public void BrokenLicense_OnASoldBuild_StillLeavesTheFreeEdition()
    {
        var path = Write(Pro());
        File.WriteAllText(path, "not a license");
        var edition = Edition(Build(ProductInfo.ReleaseChannel), path);

        Assert.True(edition.Allows(ProductFeatures.Simulation));
        Assert.NotNull(edition.LicenseProblem);
    }

    [Theory]
    [InlineData(ProductInfo.DevChannel)]
    [InlineData(ProductInfo.TestChannel)]
    public void DevelopmentAndTestBuilds_AreNotLimited(string channel)
    {
        var edition = Edition(Build(channel), Absent());

        Assert.False(edition.IsFree);
        Assert.Equal(int.MaxValue, edition.MaxDevices);
        Assert.True(edition.Allows(ProductFeatures.Headless));
        Assert.True(edition.Allows(ProductFeatures.MxComponent));
    }

    [Fact]
    public void Channels_ThatAreNotDevOrTest_AreSold()
    {
        Assert.True(Build(ProductInfo.ReleaseChannel).IsSoldBuild);
        Assert.False(Build(ProductInfo.TestChannel).IsSoldBuild);
        Assert.False(Build(ProductInfo.DevChannel).IsSoldBuild);
    }

    [Fact]
    public void PurchaseAddress_IsReadFromTheBuildStamp()
    {
        var product = ProductInfo.Parse("0.2.0+abc", new Dictionary<string, string> { ["VvChannel"] = "release", ["VvPurchaseUrl"] = " https://example.test/buy " });

        Assert.Equal("https://example.test/buy", product.PurchaseUrl);
    }
}
