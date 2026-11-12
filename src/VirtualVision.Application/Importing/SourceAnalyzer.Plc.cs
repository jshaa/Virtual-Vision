using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace VirtualVision.Application.Importing;

/// <summary>Raw sockets, binary records and MELSEC PLC access through MX Component.</summary>
public static partial class SourceAnalyzer
{
    private static readonly HashSet<string> MxReads = new(StringComparer.Ordinal) { "GetDevice", "GetDevice2", "ReadDeviceBlock", "ReadDeviceBlock2", "ReadDeviceRandom", "ReadDeviceRandom2" };
    private static readonly HashSet<string> MxWrites = new(StringComparer.Ordinal) { "SetDevice", "SetDevice2", "WriteDeviceBlock", "WriteDeviceBlock2", "WriteDeviceRandom", "WriteDeviceRandom2" };

    [GeneratedRegex(@"^(X|Y|M|L|F|V|B|SM|SB|TS|TC|SS|SC|CS|CC|D|W|R|ZR|SD|SW|TN|SN|CN|Z)[0-9A-F]+$", RegexOptions.IgnoreCase)]
    private static partial Regex MelsecAddress();

    [GeneratedRegex(@"^(X|Y|M|L|F|V|B|SM|SB|TS|TC|SS|SC|CS|CC)[0-9A-F]+$", RegexOptions.IgnoreCase)]
    private static partial Regex MelsecBit();

    [GeneratedRegex(@"default (?<value>\S*) \((?<section>[^/]+) / (?<key>[^)]+)\)$")]
    private static partial Regex IniTrail();

    // ---- raw sockets ----

    // A Socket bound to IPAddress.Any is a server; one connected to an address is a client. TcpClient and TcpListener are
    // handled by FindPeers.
    private static IEnumerable<TcpPeerFinding> FindSocketPeers(Index index)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in index.Creations.GetValueOrDefault("IPEndPoint", []))
        {
            if (endpoint.ArgumentList is not { Arguments.Count: 2 } arguments)
            {
                continue;
            }

            var owner = endpoint.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
            if (owner is null || !owner.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(c => TypeName(c.Type) == "Socket"))
            {
                continue;
            }

            var address = arguments.Arguments[0].Expression.ToString();
            var isServer = address.Contains("IPAddress.Any", StringComparison.Ordinal) || address.Contains("IPAddress.IPv6Any", StringComparison.Ordinal);
            var isClient = !isServer && owner.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => MethodName(i) is "Connect" or "ConnectAsync" or "BeginConnect");
            if (!isServer && !isClient)
            {
                continue;
            }

            var port = Trace(index, arguments.Arguments[1].Expression);
            var key = $"{isServer}:{port.Value ?? arguments.Arguments[1].ToString()}";
            if (!seen.Add(key))
            {
                continue;
            }

            var record = RecordFor(index, owner);
            var (framing, certainty, reason) = record is { } fields
                ? ("struct", fields.Certainty, $"{fields.Type}: [StructLayout] record of {fields.Fields.Sum(f => SizeOfField(f))} bytes")
                : Framing(index, owner);
            var name = Regex.Replace(owner.Identifier.Text.Replace("Module", string.Empty, StringComparison.Ordinal), "[^A-Za-z0-9]+", string.Empty).ToLowerInvariant();
            yield return new TcpPeerFinding(
                (name.Length == 0 ? "socket" : name) + (isServer ? string.Empty : "-client"),
                ProgramIsClient: !isServer,
                port,
                isServer ? new TracedValue("127.0.0.1", Certainty.Likely, []) : Trace(index, arguments.Arguments[0].Expression),
                framing,
                certainty,
                reason,
                TextEncoding(owner),
                Where(endpoint))
            {
                Fields = record?.Fields,
            };
        }
    }

    // ---- binary records ----

    private sealed record Record(string Type, IReadOnlyList<StructFieldFinding> Fields, Certainty Certainty);

    private static int SizeOfField(StructFieldFinding field) => field.Type switch
    {
        "int8" or "uint8" => 1,
        "int16" or "uint16" => 2,
        "int64" or "float64" => 8,
        "text" or "bytes" => field.Length,
        _ => 4,
    };

    // The [StructLayout(Sequential)] class the socket code exchanges: one declared in the same file, else one the file names.
    private static Record? RecordFor(Index index, ClassDeclarationSyntax socketClass)
    {
        var records = index.Trees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            .Where(t => t.AttributeLists.SelectMany(l => l.Attributes).Any(a => TypeName(a.Name) is "StructLayout" or "StructLayoutAttribute" && a.ToString().Contains("Sequential", StringComparison.Ordinal)))
            .ToList();
        var file = socketClass.SyntaxTree;
        var used = records.FirstOrDefault(r => r.SyntaxTree == file)
            ?? records.FirstOrDefault(r => file.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.Text == r.Identifier.Text));
        if (used is null)
        {
            return null;
        }

        var certainty = Certainty.Certain;
        var fields = new List<StructFieldFinding>();
        foreach (var field in used.Members.OfType<FieldDeclarationSyntax>().Where(f => !f.Modifiers.Any(SyntaxKind.StaticKeyword) && !f.Modifiers.Any(SyntaxKind.ConstKeyword)))
        {
            var marshal = field.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => TypeName(a.Name) is "MarshalAs" or "MarshalAsAttribute");
            var size = marshal?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.Text == "SizeConst")?.Expression is LiteralExpressionSyntax literal && int.TryParse(literal.Token.ValueText, out var n) ? n : 0;
            var type = field.Declaration.Type.ToString() switch
            {
                "int" or "Int32" or "bool" => "int32",
                "uint" or "UInt32" => "uint32",
                "short" or "Int16" => "int16",
                "ushort" or "UInt16" => "uint16",
                "long" or "Int64" => "int64",
                "float" or "Single" => "float32",
                "double" or "Double" => "float64",
                "byte" => "uint8",
                "sbyte" => "int8",
                "byte[]" or "string" when size > 0 => "text",
                _ => null,
            };
            if (type is null)
            {
                certainty = Certainty.Unverified; // A field type this framing cannot describe: the record must be checked.
                continue;
            }

            foreach (var variable in field.Declaration.Variables)
            {
                var initial = variable.Initializer?.Value is PrefixUnaryExpressionSyntax or LiteralExpressionSyntax ? variable.Initializer.Value.ToString() : null;
                fields.Add(new StructFieldFinding(FieldName(variable.Identifier.Text), type, type == "text" ? size : 0, type == "text" ? null : initial is null or "false" ? "0" : initial));
            }
        }

        return fields.Count == 0 ? null : new Record(used.Identifier.Text, fields, certainty);
    }

    // s_messageIndex -> messageIndex, m_defect_result -> defectResult.
    private static string FieldName(string name)
    {
        var parts = Regex.Replace(name, "^(s_|m_|_)", string.Empty).Split('_', StringSplitOptions.RemoveEmptyEntries);
        var joined = string.Concat(parts.Select((p, i) => i == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
        return joined.Length == 0 ? name : char.ToLowerInvariant(joined[0]) + joined[1..];
    }

    // ---- MX Component ----

    private static IReadOnlyList<PlcFinding> FindPlcs(Index index)
    {
        var creations = index.Creations.Where(c => Regex.IsMatch(c.Key, "^Act(Utl|Prog)Type")).SelectMany(c => c.Value).ToList();
        if (creations.Count == 0)
        {
            return [];
        }

        var tags = new Dictionary<string, (TracedValue Address, bool Reads, bool Writes, string? Section, string? Key, SourceLocation Where)>(StringComparer.Ordinal);
        foreach (var (name, calls) in index.Invocations.Where(i => MxReads.Contains(i.Key) || MxWrites.Contains(i.Key)))
        {
            foreach (var call in calls.Where(c => c.ArgumentList.Arguments.Count >= 2 && IsUsed(index, c)))
            {
                var argument = call.ArgumentList.Arguments[0].Expression;
                if (argument is IdentifierNameSyntax variable && call.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault() is { } holder &&
                    (holder.ParameterList.Parameters.Any(p => p.Identifier.Text == variable.Identifier.Text) ||
                     holder.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.Text == variable.Identifier.Text)))
                {
                    continue; // A helper's parameter or local holding an address: the real tags are named elsewhere.
                }

                var tag = argument is LiteralExpressionSyntax literal ? literal.Token.ValueText : LastName(argument) ?? argument.ToString();
                if (!tags.TryGetValue(tag, out var entry))
                {
                    var address = Trace(index, argument);
                    var ini = address.Trail.Select(t => IniTrail().Match(t)).FirstOrDefault(m => m.Success);
                    entry = (address, false, false, ini?.Groups["section"].Value.Trim(), ini?.Groups["key"].Value.Trim(), Where(call));
                }

                tags[tag] = entry with { Reads = entry.Reads || MxReads.Contains(name), Writes = entry.Writes || MxWrites.Contains(name) };
            }
        }

        var station = index.Assignments.GetValueOrDefault("ActLogicalStationNumber", []).Select(a => Trace(index, a.Right)).FirstOrDefault()
            ?? new TracedValue(null, Certainty.Unverified, []);
        var found = tags
            .Select(t => new PlcTagFinding(t.Key, t.Value.Address.Value is { } value && MelsecAddress().IsMatch(value) ? t.Value.Address : t.Value.Address with { Value = null, Certainty = Certainty.Unverified },
                t.Value.Reads, t.Value.Writes, t.Value.Section, t.Value.Key, t.Value.Where))
            .OrderBy(t => t.Where.File, StringComparer.Ordinal).ThenBy(t => t.Where.Line)
            .ToList();
        return [new PlcFinding(TypeName(creations[0].Type), found, station, Where(creations[0]))];
    }

    // A call in a helper such as Bit_ON_OFF(string name, bool on) { switch (name) { case "READY": SetDevice(...) } } counts
    // only for the names some caller passes: the sequence calls it with "READY", a test button may pass any name.
    private static bool IsUsed(Index index, InvocationExpressionSyntax call)
    {
        var section = call.Ancestors().OfType<SwitchSectionSyntax>().FirstOrDefault();
        if (section?.Parent is not SwitchStatementSyntax { Expression: IdentifierNameSyntax selector } ||
            call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is not { } method ||
            method.ParameterList.Parameters.IndexOf(p => p.Identifier.Text == selector.Identifier.Text) is not (>= 0 and var position))
        {
            return true;
        }

        var labels = section.Labels.OfType<CaseSwitchLabelSyntax>().Select(l => (l.Value as LiteralExpressionSyntax)?.Token.ValueText).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return SomeCallerPasses(index, method.Identifier.Text, position, labels, 0);
    }

    // True when a call passes one of the names, directly or through a helper that hands its own parameter on, such as
    // FORCE_BIT_CHANGE("HEARTBEAT") calling Bit_ON_OFF(name, ...).
    private static bool SomeCallerPasses(Index index, string method, int position, HashSet<string> names, int depth)
    {
        foreach (var call in index.Invocations.GetValueOrDefault(method, []).Where(i => i.ArgumentList.Arguments.Count > position))
        {
            switch (call.ArgumentList.Arguments[position].Expression)
            {
                case LiteralExpressionSyntax literal when names.Contains(literal.Token.ValueText):
                    return true;
                case IdentifierNameSyntax passed when depth < 3 &&
                    call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } caller &&
                    caller.ParameterList.Parameters.IndexOf(p => p.Identifier.Text == passed.Identifier.Text) is >= 0 and var next &&
                    caller.Identifier.Text != method &&
                    SomeCallerPasses(index, caller.Identifier.Text, next, names, depth + 1):
                    return true;
            }
        }

        return false;
    }

    /// <summary>True when a MELSEC address names a bit device (X, Y, M, B and the like).</summary>
    /// <param name="address">The address.</param>
    /// <returns>True for a bit device.</returns>
    public static bool IsBitDevice(string address) => MelsecBit().IsMatch(address);

    // ---- serial ports ----

    private static IEnumerable<NativeFinding> FindSerialPorts(Index index) =>
        index.Creations.GetValueOrDefault("SerialPort", []).Take(1)
            .Select(c => new NativeFinding("SerialPort", "Serial port (RS-232/RS-485)", "-", false, Where(c)));
}
