using VirtualVision.Infrastructure.Licensing;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>Installing a received license file, and the policy that decides what a license allows.</summary>
public sealed class LicenseInstallTests
{
    private const string Machine = "machine-a";
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly (string PrivateKeyPem, string PublicKeyPem) Keys = SignedLicenseService.GenerateKeyPair();

    private static string Temp() => Directory.CreateTempSubdirectory("vv-lic").FullName;

    private static string Issue(LicensePayload payload)
    {
        var path = Path.Combine(Temp(), "received.vvlic");
        File.WriteAllText(path, SignedLicenseService.Issue(payload, Keys.PrivateKeyPem));
        return path;
    }

    private static LicensePayload Valid() => new() { Licensee = "ACME", Edition = "Pro", Features = [ProductFeatures.Simulation], MachineId = Machine, ExpiresUtc = Now.AddDays(365) };

    [Fact]
    public void ValidLicense_IsCopiedIntoPlace_AndThenReadAsLicensed()
    {
        var target = Path.Combine(Temp(), "machine", "license.vvlic");

        var result = LicenseInstaller.Install(Issue(Valid()), target, Keys.PublicKeyPem, Machine, Now);

        Assert.True(result.Installed);
        Assert.Contains("ACME", result.Message, StringComparison.Ordinal);
        Assert.Equal(LicenseStatus.Licensed, new SignedLicenseService(target, Keys.PublicKeyPem, Machine, Now).Current.Status);
    }

    [Fact]
    public void LicenseForAnotherPc_IsRefused_AndTheWorkingOneIsKept()
    {
        var target = Path.Combine(Temp(), "license.vvlic");
        LicenseInstaller.Install(Issue(Valid()), target, Keys.PublicKeyPem, Machine, Now);
        var before = File.ReadAllText(target);
        var other = Valid();
        other.MachineId = "machine-b";

        var result = LicenseInstaller.Install(Issue(other), target, Keys.PublicKeyPem, Machine, Now);

        Assert.False(result.Installed);
        Assert.Equal(LicenseStatus.Invalid, result.License.Status);
        Assert.Equal(before, File.ReadAllText(target));
    }

    [Fact]
    public void ExpiredLicense_IsRefused()
    {
        var expired = Valid();
        expired.ExpiresUtc = Now.AddDays(-1);

        var result = LicenseInstaller.Install(Issue(expired), Path.Combine(Temp(), "license.vvlic"), Keys.PublicKeyPem, Machine, Now);

        Assert.False(result.Installed);
        Assert.Equal(LicenseStatus.Expired, result.License.Status);
    }

    [Fact]
    public void BuildWithoutAKey_CannotInstall_AndSaysWhy()
    {
        var target = Path.Combine(Temp(), "license.vvlic");

        var result = LicenseInstaller.Install(Issue(Valid()), target, null, Machine, Now);

        Assert.False(result.Installed);
        Assert.False(File.Exists(target));
        Assert.Contains("검증 키", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingFile_IsReported()
    {
        var result = LicenseInstaller.Install(Path.Combine(Temp(), "none.vvlic"), Path.Combine(Temp(), "license.vvlic"), Keys.PublicKeyPem, Machine, Now);

        Assert.False(result.Installed);
    }

    private sealed class NothingAllowed : ILicensePolicy
    {
        public bool Allows(LicenseInfo license, string feature) => false;
    }

    [Fact]
    public void Policy_CanBeSwapped_WithoutTouchingVerification()
    {
        var absent = Path.Combine(Temp(), "absent.vvlic");

        Assert.True(new SignedLicenseService(absent, Keys.PublicKeyPem, Machine, Now).HasFeature(ProductFeatures.Simulation));
        var strict = new SignedLicenseService(absent, Keys.PublicKeyPem, Machine, Now, new NothingAllowed());

        Assert.Equal(LicenseStatus.Evaluation, strict.Current.Status);
        Assert.False(strict.HasFeature(ProductFeatures.Simulation));
    }

    [Fact]
    public void DefaultPolicy_GrantsOnlyListedFeatures_ToALicense()
    {
        var target = Path.Combine(Temp(), "license.vvlic");
        LicenseInstaller.Install(Issue(Valid()), target, Keys.PublicKeyPem, Machine, Now);
        var service = new SignedLicenseService(target, Keys.PublicKeyPem, Machine, Now);

        Assert.True(service.HasFeature(ProductFeatures.Simulation));
        Assert.False(service.HasFeature(ProductFeatures.MxComponent));
    }
}
