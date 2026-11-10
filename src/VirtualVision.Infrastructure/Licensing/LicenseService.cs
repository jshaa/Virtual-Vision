using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>The state of the installed license.</summary>
public enum LicenseStatus
{
    /// <summary>No license is installed. Runs as an evaluation.</summary>
    Evaluation,

    /// <summary>A valid license is installed.</summary>
    Licensed,

    /// <summary>A license is installed but its term has ended.</summary>
    Expired,

    /// <summary>A license is installed but failed validation: altered, for another PC, or unreadable.</summary>
    Invalid,

    /// <summary>A valid license whose update period ended before this version was built. Older versions still accept it.</summary>
    UpdatesEnded,
}

/// <summary>What a license grants. This is the signed content of a license file.</summary>
public sealed class LicensePayload
{
    /// <summary>Who the license was issued to.</summary>
    public string Licensee { get; set; } = string.Empty;

    /// <summary>Edition name.</summary>
    public string Edition { get; set; } = string.Empty;

    /// <summary>Granted feature names.</summary>
    public List<string> Features { get; set; } = [];

    /// <summary>The PC it is locked to. Null allows any PC.</summary>
    public string? MachineId { get; set; }

    /// <summary>When the term ends. Null never expires.</summary>
    public DateTimeOffset? ExpiresUtc { get; set; }

    /// <summary>
    /// For a perpetual license with a period of updates: the last day on which a build it covers may have been made.
    /// Versions built later fall back to the free edition; earlier ones keep working forever. Null covers every version.
    /// </summary>
    public DateTimeOffset? UpdatesUntilUtc { get; set; }
}

/// <summary>The result of checking the installed license.</summary>
/// <param name="Status">The license's state.</param>
/// <param name="Payload">The license content, when it could be verified.</param>
/// <param name="Message">Text to show the user.</param>
public sealed record LicenseInfo(LicenseStatus Status, LicensePayload? Payload, string Message)
{
    /// <summary>Short text for the title bar.</summary>
    public string DisplayText => Status switch
    {
        LicenseStatus.Licensed => Payload!.Edition,
        LicenseStatus.Expired => Loc.T("라이선스 만료"),
        LicenseStatus.Invalid => Loc.T("라이선스 오류"),
        LicenseStatus.UpdatesEnded => Loc.T("업데이트 기간 종료"),
        _ => Loc.T("평가판"),
    };
}

/// <summary>Answers licensing questions. The rest of the product asks only this, so the policy can change without touching it.</summary>
public interface ILicenseService
{
    /// <summary>The current license state.</summary>
    LicenseInfo Current { get; }

    /// <summary>Asks whether a feature is available.</summary>
    /// <param name="feature">The feature name.</param>
    /// <returns>True when it may be used.</returns>
    bool HasFeature(string feature);
}

/// <summary>Identifies this PC for machine-locked licenses.</summary>
public static class MachineIdentity
{
    /// <summary>Computes a stable, non-reversible id for this PC.</summary>
    /// <returns>The id.</returns>
    public static string Current()
    {
        var source = Environment.MachineName;
        if (OperatingSystem.IsWindows())
        {
            source += "|" + Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", string.Empty);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..32];
    }
}

/// <summary>
/// Validates an offline license file signed with the vendor's private key, for plants without internet access. This keeps
/// honest customers honest. It is not copy protection: a determined attacker can patch any .NET program.
/// </summary>
public sealed class SignedLicenseService : ILicenseService
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly ILicensePolicy _policy;

    /// <summary>Checks a license file.</summary>
    /// <param name="licensePath">The file. It may be absent.</param>
    /// <param name="publicKeyPem">The vendor's public key. Null means no key has been configured in this build.</param>
    /// <param name="machineId">This PC's id.</param>
    /// <param name="utcNow">The current time.</param>
    /// <param name="policy">What each license state allows. Defaults to <see cref="EvaluationFirstPolicy"/>.</param>
    /// <param name="buildDate">This version's build date, checked against a license's update period. Null skips the check.</param>
    public SignedLicenseService(string licensePath, string? publicKeyPem, string machineId, DateTimeOffset utcNow, ILicensePolicy? policy = null, DateOnly? buildDate = null)
    {
        _policy = policy ?? EvaluationFirstPolicy.Instance;
        Current = Evaluate(licensePath, publicKeyPem, machineId, utcNow, buildDate);
    }

    /// <inheritdoc />
    public LicenseInfo Current { get; }

    /// <summary>The installed license of this PC, checked the way this build sells: free edition for sold builds.</summary>
    /// <param name="paths">The data folders.</param>
    /// <param name="product">The build.</param>
    /// <returns>The license service.</returns>
    public static SignedLicenseService ForProduct(Hosting.AppPaths paths, Hosting.ProductInfo product)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(product);
        return new SignedLicenseService(paths.LicenseFile, ProductLicenseKey.PublicKeyPem, MachineIdentity.Current(), DateTimeOffset.UtcNow, LicensePolicies.For(product), product.BuildDate);
    }

    /// <summary>
    /// Builds the plugin loader's license check: a plugin that names a feature loads only when the policy allows it.
    /// </summary>
    /// <param name="service">The license service.</param>
    /// <returns>The check.</returns>
    public static Func<PluginManifest, bool> PluginPolicy(ILicenseService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return manifest => manifest.RequiredLicenseFeature is null || service.HasFeature(manifest.RequiredLicenseFeature);
    }

    /// <inheritdoc />
    public bool HasFeature(string feature) => _policy.Allows(Current, feature);

    /// <summary>Creates a key pair. Vendor tooling only (<c>vvlic</c>); not offered by the customer's <c>vv</c>.</summary>
    /// <returns>The private and public keys as PEM text.</returns>
    public static (string PrivateKeyPem, string PublicKeyPem) GenerateKeyPair()
    {
        using var rsa = RSA.Create(3072);
        return (rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    /// <summary>Creates license file content. Vendor tooling only (<c>vvlic</c>); needs the private key, which never ships.</summary>
    /// <param name="payload">What the license grants.</param>
    /// <param name="privateKeyPem">The vendor's private key.</param>
    /// <returns>The license file's text.</returns>
    public static string Issue(LicensePayload payload, string privateKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, Options);
        var signature = rsa.SignData(payloadBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        // The payload is signed as exact bytes and kept encoded, so no JSON normalization rules can make a signature mismatch.
        return JsonSerializer.Serialize(new LicenseFile { Payload = Convert.ToBase64String(payloadBytes), Signature = Convert.ToBase64String(signature) }, Options);
    }

    private static LicenseInfo Evaluate(string licensePath, string? publicKeyPem, string machineId, DateTimeOffset utcNow, DateOnly? buildDate)
    {
        if (!File.Exists(licensePath))
        {
            return new LicenseInfo(LicenseStatus.Evaluation, null, Loc.T("라이선스가 설치되어 있지 않습니다."));
        }

        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return new LicenseInfo(LicenseStatus.Evaluation, null, Loc.T("이 빌드에는 라이선스 검증 키가 설정되어 있지 않아 설치한 라이선스를 확인할 수 없습니다."));
        }

        LicensePayload? payload;
        try
        {
            var file = JsonSerializer.Deserialize<LicenseFile>(File.ReadAllText(licensePath), Options)
                ?? throw new InvalidDataException("empty file");
            var payloadBytes = Convert.FromBase64String(file.Payload);
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (!rsa.VerifyData(payloadBytes, Convert.FromBase64String(file.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            {
                return new LicenseInfo(LicenseStatus.Invalid, null, Loc.T("라이선스 파일의 서명이 올바르지 않습니다."));
            }

            payload = JsonSerializer.Deserialize<LicensePayload>(payloadBytes, Options) ?? throw new InvalidDataException("empty payload");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return new LicenseInfo(LicenseStatus.Invalid, null, Loc.T("라이선스 파일을 읽을 수 없습니다: ") + ex.Message);
        }

        if (payload.MachineId is { } locked && !string.Equals(locked, machineId, StringComparison.OrdinalIgnoreCase))
        {
            return new LicenseInfo(LicenseStatus.Invalid, null, Loc.T("다른 PC에 발급된 라이선스입니다."));
        }

        if (payload.ExpiresUtc is { } expires && expires < utcNow)
        {
            return new LicenseInfo(LicenseStatus.Expired, payload, Loc.F("라이선스가 {0:yyyy-MM-dd}에 만료되었습니다.", expires));
        }

        if (payload.UpdatesUntilUtc is { } updatesUntil && buildDate is { } built && DateOnly.FromDateTime(updatesUntil.UtcDateTime) < built)
        {
            return new LicenseInfo(LicenseStatus.UpdatesEnded, payload,
                Loc.F("이 라이선스의 업데이트 기간은 {0:yyyy-MM-dd}까지라서, {1:yyyy-MM-dd}에 만든 이 버전에는 적용되지 않습니다. 그 전에 나온 버전을 쓰거나 업데이트 기간을 연장하세요.", updatesUntil, built));
        }

        return new LicenseInfo(LicenseStatus.Licensed, payload, $"{payload.Licensee}: {payload.Edition}");
    }

    private sealed class LicenseFile
    {
        public string Payload { get; set; } = string.Empty;

        public string Signature { get; set; } = string.Empty;
    }
}

/// <summary>The public half of the vendor's license key, compiled into the product.</summary>
public static class ProductLicenseKey
{
    /// <summary>
    /// Null until a production key pair exists. Generate one with <c>vv license keygen</c>, keep the private key out of the
    /// repository, and paste the public key here. It must be compiled in: a key file beside the executable could simply
    /// be replaced by anyone who wanted to sign their own license.
    /// </summary>
    public const string? PublicKeyPem = null;
}
