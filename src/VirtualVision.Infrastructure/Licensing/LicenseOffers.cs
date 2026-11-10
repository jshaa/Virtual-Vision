using System.Globalization;
using System.Text;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>
/// The licenses the vendor sells, as payloads ready to sign with <c>vvlic</c>: a time-limited trial of every feature, and
/// a perpetual license with a period of updates. Kept here rather than in the tool so the rules are tested.
/// </summary>
public static class LicenseOffers
{
    /// <summary>The edition name of trial licenses.</summary>
    public const string TrialEdition = "Trial";

    /// <summary>The usual edition name of a purchased license.</summary>
    public const string ProEdition = "Pro";

    /// <summary>Days a trial lasts unless the vendor says otherwise.</summary>
    public const int DefaultTrialDays = 30;

    /// <summary>Months of updates included with a perpetual license unless the vendor says otherwise.</summary>
    public const int DefaultUpdateMonths = 12;

    /// <summary>Every feature for a limited time, locked to one PC. Afterwards the PC runs as the free edition.</summary>
    /// <param name="licensee">Who it is for.</param>
    /// <param name="machineId">The PC id from <c>vv license id</c> or Help > About.</param>
    /// <param name="today">The UTC issue date. The trial counts it as its first day.</param>
    /// <param name="days">How many days, 1 to 90.</param>
    /// <returns>The payload.</returns>
    public static LicensePayload Trial(string licensee, string machineId, DateOnly today, int days = DefaultTrialDays)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, 90);
        return new LicensePayload
        {
            Licensee = Required(licensee, nameof(licensee)),
            Edition = TrialEdition,
            Features = [.. ProductFeatures.All],
            MachineId = CheckMachineId(machineId),

            // Valid through the end of the last day, so a 30-day trial issued today covers 30 whole days.
            ExpiresUtc = new DateTimeOffset(today.AddDays(days).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddSeconds(-1),
        };
    }

    /// <summary>A perpetual license for one PC: never expires, and covers versions built during its update period.</summary>
    /// <param name="licensee">Who it is for.</param>
    /// <param name="machineId">The PC id.</param>
    /// <param name="purchased">The UTC purchase date. The update period starts then.</param>
    /// <param name="updateMonths">Months of updates, 0 to 60. Zero covers only versions built up to the purchase date.</param>
    /// <param name="edition">The edition name shown to the customer.</param>
    /// <param name="features">What it grants. Null grants every feature.</param>
    /// <returns>The payload.</returns>
    public static LicensePayload Perpetual(string licensee, string machineId, DateOnly purchased, int updateMonths = DefaultUpdateMonths, string edition = ProEdition, IEnumerable<string>? features = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(updateMonths);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(updateMonths, 60);
        return new LicensePayload
        {
            Licensee = Required(licensee, nameof(licensee)),
            Edition = Required(edition, nameof(edition)),
            Features = features?.ToList() ?? [.. ProductFeatures.All],
            MachineId = CheckMachineId(machineId),
            UpdatesUntilUtc = new DateTimeOffset(purchased.AddMonths(updateMonths).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        };
    }

    /// <summary>Checks a PC id as the customer copied it: 32 hexadecimal characters. Catches a truncated or mistyped id before a license is signed for it.</summary>
    /// <param name="machineId">The id.</param>
    /// <returns>The id in lower case.</returns>
    public static string CheckMachineId(string machineId)
    {
        var id = machineId?.Trim().ToLowerInvariant() ?? string.Empty;
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException($"'{machineId}' is not a PC id. It is 32 hexadecimal characters, shown by `vv license id` or Help > About.", nameof(machineId));
        }

        return id;
    }

    private static string Required(string value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name} is required.", name) : value.Trim();
}

/// <summary>
/// The vendor's record of issued licenses, one CSV row each: needed to reissue a lost file, move a license to a new PC,
/// and refuse a second trial for the same PC. Kept with the private key, outside the repository.
/// </summary>
public static class LicenseLedger
{
    /// <summary>The header row.</summary>
    public const string Header = "issued_utc,order,licensee,edition,machine_id,expires_utc,updates_until_utc,features,file";

    /// <summary>Adds a row, creating the file with its header when needed.</summary>
    /// <param name="ledgerPath">The CSV file.</param>
    /// <param name="payload">The issued license.</param>
    /// <param name="licenseFile">Where the license file was written.</param>
    /// <param name="order">The payment or order reference, or null.</param>
    /// <param name="issuedUtc">When it was issued.</param>
    public static void Append(string ledgerPath, LicensePayload payload, string licenseFile, string? order, DateTimeOffset issuedUtc)
    {
        ArgumentNullException.ThrowIfNull(payload);
        static string Date(DateTimeOffset? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        var row = string.Join(',', new[]
        {
            issuedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            order ?? string.Empty,
            payload.Licensee,
            payload.Edition,
            payload.MachineId ?? string.Empty,
            Date(payload.ExpiresUtc),
            Date(payload.UpdatesUntilUtc),
            string.Join(' ', payload.Features),
            Path.GetFileName(licenseFile),
        }.Select(Escape));
        var directory = Path.GetDirectoryName(Path.GetFullPath(ledgerPath));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        var text = (File.Exists(ledgerPath) && new FileInfo(ledgerPath).Length > 0 ? string.Empty : Header + "\r\n") + row + "\r\n";
        File.AppendAllText(ledgerPath, text, new UTF8Encoding(false));
    }

    /// <summary>Asks whether a PC already had a trial, so a customer cannot restart one by asking again.</summary>
    /// <param name="ledgerPath">The CSV file. Absent means no licenses yet.</param>
    /// <param name="machineId">The PC id.</param>
    /// <returns>True when the ledger records a trial for it.</returns>
    public static bool HadTrial(string ledgerPath, string machineId)
    {
        if (!File.Exists(ledgerPath))
        {
            return false;
        }

        var id = machineId.Trim();
        return File.ReadLines(ledgerPath).Skip(1).Select(Split).Any(cells =>
            cells.Count > 4
            && string.Equals(cells[3], LicenseOffers.TrialEdition, StringComparison.OrdinalIgnoreCase)
            && string.Equals(cells[4], id, StringComparison.OrdinalIgnoreCase));
    }

    private static string Escape(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static List<string> Split(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString());
        return cells;
    }
}
