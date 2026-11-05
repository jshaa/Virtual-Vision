using System.Text;
using System.Text.Json;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using VirtualVision.Infrastructure.Plugins;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

public sealed class CommercialTests
{
    private const string Machine = "machine-a";
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly (string PrivateKeyPem, string PublicKeyPem) Keys = SignedLicenseService.GenerateKeyPair();

    private static string TempDirectory() => Directory.CreateTempSubdirectory("vv-infra").FullName;

    private static string WriteLicense(LicensePayload payload, string? privateKey = null)
    {
        var path = Path.Combine(TempDirectory(), "license.vvlic");
        File.WriteAllText(path, SignedLicenseService.Issue(payload, privateKey ?? Keys.PrivateKeyPem));
        return path;
    }

    private static SignedLicenseService Check(string path, string? publicKey = null) =>
        new(path, publicKey ?? Keys.PublicKeyPem, Machine, Now);

    private static LicensePayload Pro() => new() { Licensee = "ACME", Edition = "Pro", Features = ["opc-ua"], MachineId = Machine, ExpiresUtc = Now.AddDays(30) };

    [Fact]
    public void NoLicense_RunsAsEvaluation_WithAllFeatures()
    {
        var service = Check(Path.Combine(TempDirectory(), "absent.vvlic"));

        Assert.Equal(LicenseStatus.Evaluation, service.Current.Status);
        Assert.True(service.HasFeature("anything"));
        Assert.Equal("평가판", service.Current.DisplayText);
    }

    [Fact]
    public void ValidLicense_GrantsOnlyListedFeatures()
    {
        var service = Check(WriteLicense(Pro()));

        Assert.Equal(LicenseStatus.Licensed, service.Current.Status);
        Assert.Equal("Pro", service.Current.DisplayText);
        Assert.True(service.HasFeature("OPC-UA"));
        Assert.False(service.HasFeature("other"));
    }

    [Fact]
    public void TamperedPayload_IsInvalid_AndGrantsNothing()
    {
        var path = WriteLicense(Pro());
        using var original = JsonDocument.Parse(File.ReadAllText(path));
        var forged = Encoding.UTF8.GetString(Convert.FromBase64String(original.RootElement.GetProperty("payload").GetString()!)).Replace("Pro", "Max", StringComparison.Ordinal);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(forged)),
            signature = original.RootElement.GetProperty("signature").GetString(),
        }));

        var service = Check(path);

        Assert.Equal(LicenseStatus.Invalid, service.Current.Status);
        Assert.False(service.HasFeature("opc-ua"));
    }

    [Fact]
    public void LicenseSignedWithAnotherKey_IsInvalid()
    {
        var other = SignedLicenseService.GenerateKeyPair();

        Assert.Equal(LicenseStatus.Invalid, Check(WriteLicense(Pro(), other.PrivateKeyPem)).Current.Status);
    }

    [Fact]
    public void LicenseForAnotherMachine_IsInvalid()
    {
        var payload = Pro();
        payload.MachineId = "machine-b";

        var service = Check(WriteLicense(payload));

        Assert.Equal(LicenseStatus.Invalid, service.Current.Status);
        Assert.Contains("다른 PC", service.Current.Message);
    }

    [Fact]
    public void ExpiredLicense_LosesFeatures_ButReportsWhen()
    {
        var payload = Pro();
        payload.ExpiresUtc = Now.AddDays(-1);

        var service = Check(WriteLicense(payload));

        Assert.Equal(LicenseStatus.Expired, service.Current.Status);
        Assert.False(service.HasFeature("opc-ua"));
        Assert.Contains("2026-11-04", service.Current.Message);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("""{ "payload": "!!!", "signature": "!!!" }""")]
    [InlineData("""{ "payload": "", "signature": "" }""")]
    public void DamagedFile_IsInvalid_NeverThrows(string content)
    {
        var path = Path.Combine(TempDirectory(), "license.vvlic");
        File.WriteAllText(path, content);

        Assert.Equal(LicenseStatus.Invalid, Check(path).Current.Status);
    }

    [Fact]
    public void BuildWithoutConfiguredKey_RunsAsEvaluation()
    {
        var service = new SignedLicenseService(WriteLicense(Pro()), null, Machine, Now);

        Assert.Equal(LicenseStatus.Evaluation, service.Current.Status);
        Assert.Contains("검증 키", service.Current.Message);
    }

    [Fact]
    public void PluginPolicy_BlocksOnlyPluginsWhoseFeatureIsMissing()
    {
        var policy = SignedLicenseService.PluginPolicy(Check(WriteLicense(Pro())));

        Assert.True(policy(new PluginManifest()));
        Assert.True(policy(new PluginManifest { RequiredLicenseFeature = "opc-ua" }));
        Assert.False(policy(new PluginManifest { RequiredLicenseFeature = "ethernet-ip" }));
    }

    [Fact]
    public void MachineIdentity_IsStable_AndHidesTheSource()
    {
        var id = MachineIdentity.Current();

        Assert.Equal(id, MachineIdentity.Current());
        Assert.Equal(32, id.Length);
        Assert.DoesNotContain(Environment.MachineName, id, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settings_RoundTrip_AndMissingFileGivesDefaults()
    {
        var path = Path.Combine(TempDirectory(), "sub", "settings.json");

        var defaults = AppSettings.Load(path, out var noProblem);
        Assert.Null(noProblem);
        Assert.Equal(50051, defaults.BridgePort);

        defaults.BridgePort = 6000;
        defaults.AddRecent(@"C:\a.vvproj");
        defaults.Save(path);

        var reloaded = AppSettings.Load(path, out _);
        Assert.Equal(6000, reloaded.BridgePort);
        Assert.Equal(@"C:\a.vvproj", Assert.Single(reloaded.RecentProjects));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "bridgePort": 99999 }""")]
    public void Settings_DamagedFile_FallsBackToDefaults_AndReportsIt(string content)
    {
        var path = Path.Combine(TempDirectory(), "settings.json");
        File.WriteAllText(path, content);

        var settings = AppSettings.Load(path, out var problem);

        Assert.NotNull(problem);
        Assert.Equal(50051, settings.BridgePort);
    }

    [Fact]
    public void RecentProjects_MoveToTop_WithoutDuplicates_AndAreBounded()
    {
        var settings = new AppSettings();
        for (var i = 0; i < 15; i++)
        {
            settings.AddRecent($@"C:\p{i}.vvproj");
        }

        settings.AddRecent(@"C:\P10.VVPROJ");

        Assert.Equal(10, settings.RecentProjects.Count);
        Assert.Equal(@"C:\P10.VVPROJ", settings.RecentProjects[0]);
        Assert.Single(settings.RecentProjects, p => p.Equals(@"C:\p10.vvproj", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Paths_HonorTheRedirectVariable_AndNeverUseTheInstallFolder()
    {
        var before = Environment.GetEnvironmentVariable(AppPaths.DataDirectoryVariable);
        try
        {
            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, @"D:\portable");
            var redirected = AppPaths.Default();
            Assert.StartsWith(@"D:\portable", redirected.LogDirectory, StringComparison.Ordinal);
            Assert.StartsWith(@"D:\portable", redirected.LicenseFile, StringComparison.Ordinal);

            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, null);
            var standard = AppPaths.Default();
            Assert.DoesNotContain(AppContext.BaseDirectory, standard.SettingsFile, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, before);
        }
    }

    [Fact]
    public void Logger_WritesToRollingFile()
    {
        var directory = TempDirectory();

        using (var logger = AppLogging.Create(directory))
        {
            logger.Information("시작 {Value}", 42);
        }

        var file = Assert.Single(Directory.GetFiles(directory, "virtualvision-*.log"));
        Assert.Contains("시작 42", File.ReadAllText(file));
    }

    [Fact]
    public void CrashReport_RecordsTheException()
    {
        var directory = TempDirectory();
        Exception thrown;
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (InvalidOperationException ex)
        {
            thrown = ex;
        }

        var path = AppLogging.WriteCrashReport(directory, "test", thrown);

        var report = File.ReadAllText(path!);
        Assert.Contains("boom", report);
        Assert.Contains("Source: test", report);
        Assert.Contains(nameof(CrashReport_RecordsTheException), report);
    }

    [Fact]
    public void CrashReport_NeverThrows_WhenItCannotWrite()
    {
        var file = Path.Combine(TempDirectory(), "not-a-directory");
        File.WriteAllText(file, "x");

        Assert.Null(AppLogging.WriteCrashReport(Path.Combine(file, "crash"), "test", new InvalidOperationException("boom")));
    }
}
