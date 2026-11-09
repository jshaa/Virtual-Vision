using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>The result of installing a license file.</summary>
/// <param name="Installed">True when the file was copied into place.</param>
/// <param name="License">What the file grants, or why it was refused.</param>
/// <param name="Message">Text to show the user.</param>
public sealed record LicenseInstallResult(bool Installed, LicenseInfo License, string Message);

/// <summary>
/// Installs a license file a customer received. The file is checked first, so a wrong, damaged or expired file never
/// replaces a working license.
/// </summary>
public static class LicenseInstaller
{
    /// <summary>Checks a license file and, when it is valid for this PC, copies it to where the product reads it.</summary>
    /// <param name="source">The file the customer received.</param>
    /// <param name="target">Where the product reads the license (<c>AppPaths.LicenseFile</c>).</param>
    /// <param name="publicKeyPem">The product's verification key, or null when this build has none.</param>
    /// <param name="machineId">This PC's id.</param>
    /// <param name="utcNow">The current time.</param>
    /// <returns>What happened.</returns>
    public static LicenseInstallResult Install(string source, string target, string? publicKeyPem, string machineId, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (!File.Exists(source))
        {
            var missing = new LicenseInfo(LicenseStatus.Invalid, null, Loc.F("파일을 찾을 수 없습니다: {0}", source));
            return new LicenseInstallResult(false, missing, missing.Message);
        }

        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            var unverifiable = new LicenseInfo(LicenseStatus.Evaluation, null, string.Empty);
            return new LicenseInstallResult(false, unverifiable, Loc.T("이 빌드에는 라이선스 검증 키가 없어 라이선스를 설치할 수 없습니다. 정식 버전에서 설치하세요."));
        }

        var checkedLicense = new SignedLicenseService(source, publicKeyPem, machineId, utcNow).Current;
        if (checkedLicense.Status != LicenseStatus.Licensed)
        {
            return new LicenseInstallResult(false, checkedLicense, Loc.T("설치하지 않았습니다: ") + checkedLicense.Message);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            var temporary = target + ".tmp";
            File.Copy(source, temporary, overwrite: true);
            File.Move(temporary, target, overwrite: true);
        }
        catch (UnauthorizedAccessException)
        {
            return new LicenseInstallResult(false, checkedLicense, Loc.F("라이선스 폴더에 쓸 권한이 없습니다: {0}\n관리자 권한으로 다시 시도하세요.", Path.GetDirectoryName(target)));
        }
        catch (IOException ex)
        {
            return new LicenseInstallResult(false, checkedLicense, Loc.T("설치하지 않았습니다: ") + ex.Message);
        }

        var expiry = checkedLicense.Payload!.ExpiresUtc is { } expires ? Loc.F(", {0:yyyy-MM-dd}까지", expires) : string.Empty;
        return new LicenseInstallResult(true, checkedLicense, Loc.F("설치했습니다: {0}, {1}{2}. 다시 시작하면 적용됩니다.", checkedLicense.Payload.Licensee, checkedLicense.Payload.Edition, expiry));
    }
}
