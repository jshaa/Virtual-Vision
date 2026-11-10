using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>The licenses the vendor sells, and the record kept of them.</summary>
public sealed class LicenseOffersTests
{
    private const string Machine = "0123456789abcdef0123456789abcdef";
    private static readonly DateOnly Today = new(2026, 11, 10);
    private static readonly (string PrivateKeyPem, string PublicKeyPem) Keys = SignedLicenseService.GenerateKeyPair();

    private static LicenseInfo Check(LicensePayload payload, DateTimeOffset now, DateOnly? buildDate = null)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("vv-offer").FullName, "license.vvlic");
        File.WriteAllText(path, SignedLicenseService.Issue(payload, Keys.PrivateKeyPem));
        return new SignedLicenseService(path, Keys.PublicKeyPem, Machine, now, FreeEditionPolicy.Instance, buildDate).Current;
    }

    [Fact]
    public void Trial_CoversWholeDays_FromTheIssueDate()
    {
        var trial = LicenseOffers.Trial("ACME", Machine, Today, 30);

        Assert.Equal(LicenseOffers.TrialEdition, trial.Edition);
        Assert.Equal(ProductFeatures.All, trial.Features);
        Assert.Equal(LicenseStatus.Licensed, Check(trial, new DateTimeOffset(2026, 12, 9, 23, 59, 0, TimeSpan.Zero)).Status);
        Assert.Equal(LicenseStatus.Expired, Check(trial, new DateTimeOffset(2026, 12, 10, 0, 0, 1, TimeSpan.Zero)).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public void Trial_LengthIsBounded(int days) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => LicenseOffers.Trial("ACME", Machine, Today, days));

    [Fact]
    public void Perpetual_NeverExpires_AndCoversBuildsInItsUpdatePeriod()
    {
        var license = LicenseOffers.Perpetual("ACME", Machine, Today, updateMonths: 12);
        var muchLater = new DateTimeOffset(2035, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Null(license.ExpiresUtc);
        Assert.Equal(new DateTimeOffset(2027, 11, 10, 0, 0, 0, TimeSpan.Zero), license.UpdatesUntilUtc);
        Assert.Equal(LicenseStatus.Licensed, Check(license, muchLater, new DateOnly(2027, 11, 10)).Status);
        Assert.Equal(LicenseStatus.UpdatesEnded, Check(license, muchLater, new DateOnly(2027, 11, 11)).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdeX")]
    public void MistypedPcIds_AreRefusedBeforeSigning(string id) =>
        Assert.Throws<ArgumentException>(() => LicenseOffers.Trial("ACME", id, Today));

    [Fact]
    public void PcIds_AreAcceptedAsCopied_WithSpacesOrCapitals() =>
        Assert.Equal(Machine, LicenseOffers.CheckMachineId(" " + Machine.ToUpperInvariant() + " "));

    [Fact]
    public void Ledger_RecordsEachLicense_AndRemembersTrials()
    {
        var ledger = Path.Combine(Directory.CreateTempSubdirectory("vv-ledger").FullName, "sub", "ledger.csv");

        Assert.False(LicenseLedger.HadTrial(ledger, Machine));
        LicenseLedger.Append(ledger, LicenseOffers.Perpetual("ACME, Inc.", Machine, Today), "acme.vvlic", "order-1", DateTimeOffset.UnixEpoch);
        Assert.False(LicenseLedger.HadTrial(ledger, Machine));
        LicenseLedger.Append(ledger, LicenseOffers.Trial("ACME, Inc.", Machine, Today), "acme-trial.vvlic", null, DateTimeOffset.UnixEpoch);

        var lines = File.ReadAllLines(ledger);
        Assert.Equal(LicenseLedger.Header, lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains("\"ACME, Inc.\"", lines[1], StringComparison.Ordinal);
        Assert.True(LicenseLedger.HadTrial(ledger, Machine.ToUpperInvariant()));
        Assert.False(LicenseLedger.HadTrial(ledger, "fedcba9876543210fedcba9876543210"));
    }

    [Fact]
    public void SoldBuilds_PointToTheSeller_TestBuildsToTheirContact()
    {
        var sold = new ProductInfo("0.2.0", null, ProductInfo.ReleaseChannel, null, null);
        var test = new ProductInfo("0.2.0-test.1", null, ProductInfo.TestChannel, null, null);

        Assert.Contains("판매처", UpdateChecker.NotConfiguredMessage(sold), StringComparison.Ordinal);
        Assert.Contains("테스트 버전을 전달한 담당자", UpdateChecker.NotConfiguredMessage(test), StringComparison.Ordinal);
    }
}
