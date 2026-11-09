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
        VirtualVision license tool (vendor only)

          vvlic keygen <private.pem> <public.pem>
              Creates the key pair. Put the public key in ProductLicenseKey.PublicKeyPem and keep the private key safe,
              outside the repository. Creating a new pair invalidates every license issued with the old one.

          vvlic sign <private.pem> <out.vvlic> <licensee> <edition> [--machine ID] [--expires yyyy-MM-dd] [--feature NAME]...
              Issues a license. --machine locks it to the PC id the customer reads with `vv license id`.

          vvlic features
              Lists the feature names the product knows.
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
                case "--feature":
                    features.Add(Value());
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
            case "sign" when positional.Count == 4:
                var unknown = features.Where(f => !ProductFeatures.All.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
                if (unknown.Count > 0)
                {
                    Console.Error.WriteLine("Warning: features the product does not know yet: " + string.Join(", ", unknown));
                }

                var payload = new LicensePayload
                {
                    Licensee = positional[2],
                    Edition = positional[3],
                    Features = features,
                    MachineId = machine,
                    ExpiresUtc = expires is null ? null : DateTimeOffset.ParseExact(expires, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                };
                File.WriteAllText(positional[1], SignedLicenseService.Issue(payload, File.ReadAllText(positional[0])));
                Console.WriteLine("Issued: " + positional[1]);
                return 0;
            case "features":
                foreach (var feature in ProductFeatures.All)
                {
                    Console.WriteLine(feature);
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
