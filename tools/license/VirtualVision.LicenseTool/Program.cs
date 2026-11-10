using System.Globalization;
using System.Text;
using VirtualVision.Infrastructure.Licensing;

namespace VirtualVision.LicenseTool;

/// <summary>
/// Vendor tool for licenses: creates the key pair once and signs license files for customers. It lives apart from the
/// customer's <c>vv</c> and is never put in a package. The private key it uses must stay outside the repository and off
/// customer PCs. Exit codes: 0 success, 2 usage or input error.
/// </summary>
public static class Program
{
    private const string Usage = """
        VirtualVision license tool (vendor only). See docs/08-license-sales.md for the whole sales flow.

          vvlic keygen <private.pem> <public.pem>
              Creates the key pair. Put the public key in ProductLicenseKey.PublicKeyPem and keep the private key safe,
              outside the repository. Creating a new pair invalidates every license issued with the old one.

          vvlic trial <private.pem> <out.vvlic> <licensee> --machine ID [--days 30] [--ledger FILE] [--order REF] [--force]
              Every feature for a few days (default 30, at most 90) on one PC. Afterwards it runs as the free edition.
              With --ledger, a second trial for the same PC is refused unless --force is given.

          vvlic perpetual <private.pem> <out.vvlic> <licensee> --machine ID [--update-months 12] [--edition Pro]
                          [--feature NAME]... [--ledger FILE] [--order REF]
              A purchased license: never expires, covers versions built during its update period (default 12 months
              from today). Without --feature it grants every feature.

          vvlic sign <private.pem> <out.vvlic> <licensee> <edition> [--machine ID] [--expires yyyy-MM-dd]
                     [--updates-until yyyy-MM-dd] [--feature NAME]... [--all-features] [--ledger FILE] [--order REF]
              Any other license, field by field.

          vvlic features
              Lists the feature names the product knows.

        --ledger appends a row to a CSV record of issued licenses (keep it with the private key): needed to reissue a
        lost file or move a license to a new PC.
        """;

    /// <summary>Runs the tool.</summary>
    /// <param name="args">Command line arguments.</param>
    /// <returns>The exit code.</returns>
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            return args.Length == 0 ? Fail(Usage) : Run(args);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            return Fail("Error: " + ex.Message);
        }
    }

    private static int Run(string[] args)
    {
        var positional = new List<string>();
        var features = new List<string>();
        string? machine = null;
        string? expires = null;
        string? updatesUntil = null;
        string? ledger = null;
        string? order = null;
        string edition = LicenseOffers.ProEdition;
        var days = LicenseOffers.DefaultTrialDays;
        var updateMonths = LicenseOffers.DefaultUpdateMonths;
        var allFeatures = false;
        var force = false;
        for (var i = 1; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value.");
            switch (args[i])
            {
                case "--machine":
                    machine = Value();
                    break;
                case "--expires":
                    expires = Value();
                    break;
                case "--updates-until":
                    updatesUntil = Value();
                    break;
                case "--feature":
                    features.Add(Value());
                    break;
                case "--all-features":
                    allFeatures = true;
                    break;
                case "--days":
                    days = int.Parse(Value(), CultureInfo.InvariantCulture);
                    break;
                case "--update-months":
                    updateMonths = int.Parse(Value(), CultureInfo.InvariantCulture);
                    break;
                case "--edition":
                    edition = Value();
                    break;
                case "--ledger":
                    ledger = Value();
                    break;
                case "--order":
                    order = Value();
                    break;
                case "--force":
                    force = true;
                    break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException("Unknown option: " + args[i]);
                    }

                    positional.Add(args[i]);
                    break;
            }
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        switch (args[0])
        {
            case "keygen" when positional.Count == 2:
                if (File.Exists(positional[0]))
                {
                    return Fail("The private key file already exists. Overwriting it would invalidate every license issued, so nothing was done.");
                }

                var (privateKey, publicKey) = SignedLicenseService.GenerateKeyPair();
                File.WriteAllText(positional[0], privateKey);
                File.WriteAllText(positional[1], publicKey);
                Console.WriteLine("Created the key pair. Put the public key in ProductLicenseKey.PublicKeyPem; keep the private key outside the repository.");
                return 0;
            case "trial" when positional.Count == 3:
                var trialMachine = LicenseOffers.CheckMachineId(machine ?? throw new ArgumentException("A trial needs --machine: trials are locked to one PC."));
                if (ledger is not null && !force && LicenseLedger.HadTrial(ledger, trialMachine))
                {
                    return Fail($"The ledger already records a trial for PC {trialMachine}. Use --force to issue another anyway.");
                }

                return Issue(positional, LicenseOffers.Trial(positional[2], trialMachine, today, days), ledger, order);
            case "perpetual" when positional.Count == 3:
                var buyer = machine ?? throw new ArgumentException("A perpetual license needs --machine: it is locked to one PC.");
                WarnUnknown(features);
                return Issue(positional, LicenseOffers.Perpetual(positional[2], buyer, today, updateMonths, edition, features.Count > 0 ? features : null), ledger, order);
            case "sign" when positional.Count == 4:
                WarnUnknown(features);
                var payload = new LicensePayload
                {
                    Licensee = positional[2],
                    Edition = positional[3],
                    Features = allFeatures ? [.. ProductFeatures.All] : features,
                    MachineId = machine is null ? null : LicenseOffers.CheckMachineId(machine),
                    ExpiresUtc = Date(expires),
                    UpdatesUntilUtc = Date(updatesUntil),
                };
                return Issue(positional, payload, ledger, order);
            case "features":
                foreach (var feature in ProductFeatures.All)
                {
                    Console.WriteLine(ProductFeatures.Free.Contains(feature) ? $"{feature} (free edition)" : feature);
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    private static int Issue(List<string> positional, LicensePayload payload, string? ledger, string? order)
    {
        File.WriteAllText(positional[1], SignedLicenseService.Issue(payload, File.ReadAllText(positional[0])));
        Console.WriteLine($"Issued: {positional[1]}");
        Console.WriteLine($"  {payload.Licensee}, {payload.Edition}, PC {payload.MachineId ?? "any"}");
        if (payload.ExpiresUtc is { } expiresUtc)
        {
            Console.WriteLine($"  valid until {expiresUtc:yyyy-MM-dd}");
        }

        if (payload.UpdatesUntilUtc is { } updates)
        {
            Console.WriteLine($"  covers versions built until {updates:yyyy-MM-dd}");
        }

        if (ledger is not null)
        {
            LicenseLedger.Append(ledger, payload, positional[1], order, DateTimeOffset.UtcNow);
            Console.WriteLine($"  recorded in {ledger}");
        }

        return 0;
    }

    private static DateTimeOffset? Date(string? text) =>
        text is null ? null : DateTimeOffset.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static void WarnUnknown(List<string> features)
    {
        var unknown = features.Where(f => !ProductFeatures.All.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine("Warning: features the product does not know yet: " + string.Join(", ", unknown));
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
