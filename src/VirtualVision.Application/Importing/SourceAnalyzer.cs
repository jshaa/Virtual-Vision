using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace VirtualVision.Application.Importing;

/// <summary>
/// Reads the C# source of a program under test, without building or running it, and finds what a test needs: the TCP
/// connections it makes and their ports, how messages are framed, the protocol words it sends and waits for, the
/// controls on its forms and the vendor libraries it calls. Values are followed through constants, method parameters,
/// text boxes and INI defaults, and every finding keeps the places it came from.
/// </summary>
public static partial class SourceAnalyzer
{
    private const int MaxDepth = 8;

    /// <summary>Analyzes a source folder.</summary>
    /// <param name="root">The folder with the program's .cs files (a project or solution folder).</param>
    /// <returns>The findings.</returns>
    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public static SourceAnalysis Analyze(string root)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException(root);
        }

        var files = SourceFiles(root).ToList();
        var trees = files.Select(f => CSharpSyntaxTree.ParseText(ReadSource(f), path: Path.GetRelativePath(root, f))).ToList();
        var index = new Index(trees);
        var peers = FindPeers(index).Concat(FindSocketPeers(index)).ToList();
        var messages = FindMessages(index);
        return new SourceAnalysis(
            root,
            ProgramName(root),
            files.Count,
            peers,
            messages,
            FindReplies(messages),
            FindControls(index),
            [.. FindNatives(root, index), .. FindSerialPorts(index)],
            FindExecutable(root))
        {
            Plcs = FindPlcs(index),
        };
    }

    // ---- files ----

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(root, f)).Order(StringComparer.Ordinal);

    private static bool IsBuildOutput(string root, string file)
    {
        var parts = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar);
        return parts.Any(p => p.Equals("bin", StringComparison.OrdinalIgnoreCase) || p.Equals("obj", StringComparison.OrdinalIgnoreCase) || p.Equals("packages", StringComparison.OrdinalIgnoreCase));
    }

    // Older Korean projects are often saved in the ANSI code page rather than UTF-8.
    private static string ReadSource(string file)
    {
        var bytes = File.ReadAllBytes(file);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(949).GetString(bytes);
        }
    }

    private static string ProgramName(string root)
    {
        var project = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Where(f => !IsBuildOutput(root, f)).Order(StringComparer.Ordinal).FirstOrDefault();
        return project is null ? new DirectoryInfo(root).Name : AssemblyName(project) ?? Path.GetFileNameWithoutExtension(project);
    }

    private static string? AssemblyName(string project)
    {
        try
        {
            return XDocument.Load(project).Descendants().FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static string? FindExecutable(string root)
    {
        var names = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Where(f => !IsBuildOutput(root, f))
            .Select(p => AssemblyName(p) ?? Path.GetFileNameWithoutExtension(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(root, "*.exe", SearchOption.AllDirectories)
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(f => names.Contains(Path.GetFileNameWithoutExtension(f)) && !f.EndsWith(".vshost.exe", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    // ---- index of the source ----

    private sealed class Index
    {
        public Index(IReadOnlyList<SyntaxTree> trees)
        {
            Trees = trees;
            foreach (var tree in trees)
            {
                var root = tree.GetRoot();
                foreach (var node in root.DescendantNodes())
                {
                    switch (node)
                    {
                        case InvocationExpressionSyntax invocation when MethodName(invocation) is { } name:
                            Add(Invocations, name, invocation);
                            break;
                        case ObjectCreationExpressionSyntax creation:
                            Add(Creations, TypeName(creation.Type), creation);
                            break;
                        case VariableDeclaratorSyntax declarator when declarator.Initializer is not null && declarator.Parent?.Parent is FieldDeclarationSyntax:
                            Add(Fields, declarator.Identifier.Text, declarator.Initializer.Value);
                            break;
                        case AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression):
                            if (LastName(assignment.Left) is { } target)
                            {
                                Add(Assignments, target, assignment);
                            }

                            break;
                        case MethodDeclarationSyntax method:
                            Add(Methods, method.Identifier.Text, method);
                            break;
                        case ConstructorDeclarationSyntax constructor:
                            Add(Methods, constructor.Identifier.Text, constructor);
                            break;
                    }
                }
            }
        }

        public IReadOnlyList<SyntaxTree> Trees { get; }

        public Dictionary<string, List<InvocationExpressionSyntax>> Invocations { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<ObjectCreationExpressionSyntax>> Creations { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<ExpressionSyntax>> Fields { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, List<AssignmentExpressionSyntax>> Assignments { get; } = new(StringComparer.Ordinal);

        /// <summary>Methods and constructors by name (a constructor under its type's name).</summary>
        public Dictionary<string, List<BaseMethodDeclarationSyntax>> Methods { get; } = new(StringComparer.Ordinal);

        private static void Add<T>(Dictionary<string, List<T>> map, string key, T value)
        {
            if (!map.TryGetValue(key, out var list))
            {
                list = [];
                map[key] = list;
            }

            list.Add(value);
        }
    }

    private static string? MethodName(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        GenericNameSyntax generic => generic.Identifier.Text,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.Text,
        _ => null,
    };

    private static string TypeName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        IdentifierNameSyntax id => id.Identifier.Text,
        GenericNameSyntax generic => generic.Identifier.Text,
        _ => type.ToString(),
    };

    private static string? LastName(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        _ => null,
    };

    private static SourceLocation Where(SyntaxNode node)
    {
        var span = node.GetLocation().GetLineSpan();
        return new SourceLocation(span.Path, span.StartLinePosition.Line + 1);
    }

    private static string Short(SyntaxNode node)
    {
        var text = Regex.Replace(node.ToString(), "\\s+", " ");
        return text.Length > 90 ? text[..87] + "..." : text;
    }

    // ---- following values ----

    private static TracedValue Trace(Index index, ExpressionSyntax expression)
    {
        var trail = new List<string>();
        var certainty = Certainty.Certain;
        var value = Resolve(index, expression, 0, trail, ref certainty);
        return new TracedValue(value, value is null ? Certainty.Unverified : certainty, trail);
    }

    private static string? Resolve(Index index, ExpressionSyntax expression, int depth, List<string> trail, ref Certainty certainty)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        trail.Add($"{Where(expression)} {Short(expression)}");
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NumericLiteralExpression) || literal.IsKind(SyntaxKind.StringLiteralExpression):
                return literal.Token.ValueText;
            case ParenthesizedExpressionSyntax parenthesized:
                return Resolve(index, parenthesized.Expression, depth + 1, trail, ref certainty);
            case CastExpressionSyntax cast:
                return Resolve(index, cast.Expression, depth + 1, trail, ref certainty);
            case InvocationExpressionSyntax invocation:
                return ResolveInvocation(index, invocation, depth, trail, ref certainty);
            case MemberAccessExpressionSyntax member when member.Name.Identifier.Text == "Text" && LastName(member.Expression) is { } control:
                return ResolveControlText(index, control, trail, ref certainty);
            case MemberAccessExpressionSyntax member:
                return ResolveName(index, member, member.Name.Identifier.Text, depth, trail, ref certainty);
            case IdentifierNameSyntax identifier:
                return ResolveName(index, identifier, identifier.Identifier.Text, depth, trail, ref certainty);
            case ConditionalExpressionSyntax conditional:
                certainty = Certainty.Likely;
                return Resolve(index, conditional.WhenTrue, depth + 1, trail, ref certainty) ?? Resolve(index, conditional.WhenFalse, depth + 1, trail, ref certainty);
            default:
                return null;
        }
    }

    private static readonly HashSet<string> Conversions = new(StringComparer.Ordinal) { "Parse", "TryParse", "ToInt32", "ToInt16", "ToUInt16", "ToUInt32", "ToInt64" };
    private static readonly HashSet<string> PassThrough = new(StringComparer.Ordinal) { "Trim", "TrimStart", "TrimEnd", "ToString" };

    private static string? ResolveInvocation(Index index, InvocationExpressionSyntax invocation, int depth, List<string> trail, ref Certainty certainty)
    {
        var name = MethodName(invocation);
        var arguments = invocation.ArgumentList.Arguments;
        if (name is not null && PassThrough.Contains(name) && invocation.Expression is MemberAccessExpressionSyntax receiver)
        {
            return Resolve(index, receiver.Expression, depth + 1, trail, ref certainty);
        }

        if (name is not null && Conversions.Contains(name) && arguments.Count > 0)
        {
            return Resolve(index, arguments[0].Expression, depth + 1, trail, ref certainty);
        }

        // A settings read such as INI.Read("ROBOT", "MAIN_PORT", "20001"): the value on site is unknown, the default is not.
        var literals = arguments.Select(a => a.Expression).OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)).ToList();
        if (literals.Count >= 2)
        {
            certainty = Certainty.Likely;
            trail.Add($"{Where(invocation)} default {literals[^1].Token.ValueText} ({string.Join(" / ", literals.Take(literals.Count - 1).Select(l => l.Token.ValueText))})");
            return literals[^1].Token.ValueText;
        }

        return null;
    }

    private static string? ResolveControlText(Index index, string control, List<string> trail, ref Certainty certainty)
    {
        foreach (var assignment in index.Assignments.GetValueOrDefault("Text", []))
        {
            if (assignment.Left is MemberAccessExpressionSyntax { Expression: var owner } && LastName(owner) == control &&
                assignment.Right is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            {
                certainty = Certainty.Likely;
                trail.Add($"{Where(assignment)} {control}.Text = \"{literal.Token.ValueText}\"");
                return literal.Token.ValueText;
            }
        }

        return null;
    }

    private static string? ResolveName(Index index, ExpressionSyntax use, string name, int depth, List<string> trail, ref Certainty certainty)
    {
        var member = use.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);

        // A parameter: follow the callers of the method.
        if (member is BaseMethodDeclarationSyntax method && method.ParameterList.Parameters.IndexOf(p => p.Identifier.Text == name) is var position and >= 0)
        {
            var methodName = method is MethodDeclarationSyntax m ? m.Identifier.Text : (method as ConstructorDeclarationSyntax)?.Identifier.Text;
            var count = method.ParameterList.Parameters.Count;
            var calls = methodName is null
                ? []
                : method is ConstructorDeclarationSyntax
                    ? index.Creations.GetValueOrDefault(methodName, []).Select(c => c.ArgumentList).OfType<ArgumentListSyntax>()
                    : index.Invocations.GetValueOrDefault(methodName, []).Select(i => i.ArgumentList);
            foreach (var arguments in calls.Where(a => a.Arguments.Count == count))
            {
                var argument = arguments.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == name) ?? arguments.Arguments[position];
                var branch = new List<string>();
                var branchCertainty = certainty;
                if (Resolve(index, argument.Expression, depth + 1, branch, ref branchCertainty) is { } found)
                {
                    trail.AddRange(branch);
                    certainty = branchCertainty;
                    return found;
                }
            }
        }

        // A local or an out variable in the same method.
        if (member is not null)
        {
            foreach (var node in member.DescendantNodes())
            {
                switch (node)
                {
                    case VariableDeclaratorSyntax local when local.Identifier.Text == name && local.Initializer is not null:
                        return Resolve(index, local.Initializer.Value, depth + 1, trail, ref certainty);
                    case DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax variable } declaration when variable.Identifier.Text == name &&
                        declaration.Parent?.Parent?.Parent is InvocationExpressionSyntax tryParse && tryParse.ArgumentList.Arguments.Count > 0:
                        return Resolve(index, tryParse.ArgumentList.Arguments[0].Expression, depth + 1, trail, ref certainty);
                }
            }
        }

        // A field or constant: its initializer, then any assignment to it. Cls_Data.RUN means the RUN of Cls_Data, and a bare
        // RUN the one of the class in hand, so those come first; another class's RUN only when the owner declares none.
        var qualifier = use is MemberAccessExpressionSyntax access ? LastName(access.Expression) : use.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text;
        static string? OwnerOf(SyntaxNode node) => node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.Text;
        bool InScope(SyntaxNode node, ExpressionSyntax? left) =>
            OwnerOf(node) == qualifier || (left is MemberAccessExpressionSyntax target && LastName(target.Expression) == qualifier);
        var fields = index.Fields.GetValueOrDefault(name, []);
        var assignments = index.Assignments.GetValueOrDefault(name, []).Where(a => !a.Span.Contains(use.Span)).ToList();
        var ownerDeclares = fields.Any(f => OwnerOf(f) == qualifier) ||
            index.Trees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>()).Any(t => t.Identifier.Text == qualifier &&
                t.Members.OfType<FieldDeclarationSyntax>().Any(f => f.Declaration.Variables.Any(v => v.Identifier.Text == name)));
        var scopedFields = fields.Where(f => InScope(f, null)).ToList();
        var scopedAssignments = assignments.Where(a => InScope(a, a.Left)).ToList();
        if (!ownerDeclares)
        {
            scopedFields.AddRange(fields.Except(scopedFields));
            scopedAssignments.AddRange(assignments.Except(scopedAssignments));
        }

        foreach (var initializer in scopedFields)
        {
            var branch = new List<string>();
            var branchCertainty = certainty;
            if (Resolve(index, initializer, depth + 1, branch, ref branchCertainty) is { } found)
            {
                trail.AddRange(branch);
                certainty = branchCertainty;
                return found;
            }
        }

        foreach (var assignment in scopedAssignments)
        {
            var branch = new List<string>();
            var branchCertainty = certainty;
            if (Resolve(index, assignment.Right, depth + 1, branch, ref branchCertainty) is { } found)
            {
                trail.AddRange(branch);
                certainty = branchCertainty;
                return found;
            }
        }

        return null;
    }

    // ---- connections ----

    private static IReadOnlyList<TcpPeerFinding> FindPeers(Index index)
    {
        var peers = new List<TcpPeerFinding>();
        var wrappers = new List<ClassDeclarationSyntax>();
        foreach (var creation in index.Creations.GetValueOrDefault("TcpClient", []))
        {
            if (creation.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault() is { } owner && !wrappers.Contains(owner))
            {
                wrappers.Add(owner);
            }
        }

        foreach (var wrapper in wrappers)
        {
            var constructor = wrapper.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(c => c.ParameterList.Parameters.Any(IsPortParameter));
            if (constructor is null)
            {
                continue;
            }

            var portPosition = constructor.ParameterList.Parameters.IndexOf(IsPortParameter);
            var hostPosition = constructor.ParameterList.Parameters.IndexOf(p => p.Type?.ToString() == "string" && Regex.IsMatch(p.Identifier.Text, "ip|host|addr", RegexOptions.IgnoreCase));
            var (framing, framingCertainty, reason) = Framing(index, wrapper);
            var encoding = TextEncoding(wrapper);
            foreach (var use in index.Creations.GetValueOrDefault(wrapper.Identifier.Text, []))
            {
                if (use.ArgumentList is not { } arguments || arguments.Arguments.Count <= portPosition)
                {
                    continue;
                }

                var port = Trace(index, arguments.Arguments[portPosition].Expression);
                var host = hostPosition >= 0 && hostPosition < arguments.Arguments.Count ? Trace(index, arguments.Arguments[hostPosition].Expression) : new TracedValue(null, Certainty.Unverified, []);
                peers.Add(new TcpPeerFinding(PeerName(use, arguments, portPosition, hostPosition, peers.Count), true, port, host, framing, framingCertainty, reason, encoding, Where(use)));
            }
        }

        // Connections made without a wrapper class: new TcpClient(host, port).
        foreach (var creation in index.Creations.GetValueOrDefault("TcpClient", []))
        {
            if (creation.ArgumentList is { Arguments.Count: 2 } arguments)
            {
                var owner = creation.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
                var (framing, framingCertainty, reason) = owner is null ? ("line", Certainty.Unverified, "-") : Framing(index, owner);
                peers.Add(new TcpPeerFinding(PeerName(creation, arguments, 1, 0, peers.Count), true, Trace(index, arguments.Arguments[1].Expression), Trace(index, arguments.Arguments[0].Expression),
                    framing, framingCertainty, reason, owner is null ? "utf-8" : TextEncoding(owner), Where(creation)));
            }
        }

        // The program as a server: new TcpListener(address, port).
        foreach (var creation in index.Creations.GetValueOrDefault("TcpListener", []))
        {
            if (creation.ArgumentList is { Arguments.Count: > 0 } arguments)
            {
                var owner = creation.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
                var (framing, framingCertainty, reason) = owner is null ? ("line", Certainty.Unverified, "-") : Framing(index, owner);
                peers.Add(new TcpPeerFinding(PeerName(creation, arguments, arguments.Arguments.Count - 1, -1, peers.Count), false, Trace(index, arguments.Arguments[^1].Expression),
                    new TracedValue("127.0.0.1", Certainty.Likely, []), framing, framingCertainty, reason, owner is null ? "utf-8" : TextEncoding(owner), Where(creation)));
            }
        }

        return peers;
    }

    private static bool IsPortParameter(ParameterSyntax parameter) =>
        parameter.Type?.ToString() is "int" or "ushort" or "Int32" && parameter.Identifier.Text.Contains("port", StringComparison.OrdinalIgnoreCase);

    // The name of a connection: a text argument such as "MAIN" or "STR-CMD", else the field it is stored in.
    private static string PeerName(ExpressionSyntax creation, ArgumentListSyntax arguments, int portPosition, int hostPosition, int count)
    {
        var tag = arguments.Arguments.Where((_, i) => i != portPosition && i != hostPosition)
            .Select(a => a.Expression).OfType<LiteralExpressionSyntax>().FirstOrDefault(l => l.IsKind(SyntaxKind.StringLiteralExpression))?.Token.ValueText;
        var stored = creation.Parent switch
        {
            AssignmentExpressionSyntax assignment => LastName(assignment.Left),
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } => declarator.Identifier.Text,
            _ => null,
        };
        var name = tag ?? stored ?? $"tcp{count + 1}";
        name = Regex.Replace(name.TrimStart('_').Replace("_tcp", string.Empty, StringComparison.OrdinalIgnoreCase), "[^A-Za-z0-9-]+", "-").Trim('-').ToLowerInvariant();
        return name.Length == 0 ? $"tcp{count + 1}" : name;
    }

    // Line framing when the program cuts its input at line breaks or appends one when sending; chunk otherwise.
    private static (string Framing, Certainty Certainty, string Reason) Framing(Index index, ClassDeclarationSyntax wrapper)
    {
        var text = wrapper.ToString();
        if (Regex.IsMatch(text, @"ReadLine\s*\(|IndexOf\s*\(\s*'\\n'|IndexOf\s*\(\s*""\\n""|Split\s*\(\s*'\\n'|Split\s*\([^)]*\\r\\n"))
        {
            return ("line", Certainty.Certain, $"{wrapper.Identifier.Text}: input is cut at line breaks");
        }

        var users = index.Trees.Where(t => t.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(c => TypeName(c.Type) == wrapper.Identifier.Text)).ToList();
        foreach (var tree in users.Prepend(wrapper.SyntaxTree))
        {
            foreach (var send in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => MethodName(i) is { } n && Regex.IsMatch(n, "^(Send|Write)", RegexOptions.IgnoreCase)))
            {
                if (send.ArgumentList.ToString().Contains("\\n", StringComparison.Ordinal))
                {
                    return ("line", Certainty.Likely, $"{Where(send)}: a line break is sent after each message");
                }
            }
        }

        return ("chunk", Certainty.Likely, $"{wrapper.Identifier.Text}: no line break when sending or receiving, so each read is one message");
    }

    private static string TextEncoding(ClassDeclarationSyntax wrapper)
    {
        var text = wrapper.ToString();
        if (text.Contains("Encoding.ASCII", StringComparison.Ordinal))
        {
            return "us-ascii";
        }

        return Regex.IsMatch(text, @"Encoding\.Default|GetEncoding\(\s*(949|""euc-kr""|""ks_c_5601-1987"")") ? "ks_c_5601-1987" : "utf-8";
    }

    // ---- messages ----

    [GeneratedRegex("^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*$")]
    private static partial Regex Token();

    private static IReadOnlyList<MessageFinding> FindMessages(Index index)
    {
        var found = new Dictionary<string, (string? Name, HashSet<MessageDirection> Directions, SourceLocation Where)>(StringComparer.Ordinal);
        var constants = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tree in index.Trees)
        {
            foreach (var field in tree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>())
            {
                var isConstant = field.Modifiers.Any(SyntaxKind.ConstKeyword) || (field.Modifiers.Any(SyntaxKind.StaticKeyword) && field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword));
                if (!isConstant || field.Declaration.Type.ToString() is not ("string" or "String"))
                {
                    continue;
                }

                foreach (var variable in field.Declaration.Variables)
                {
                    if (variable.Initializer?.Value is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && IsToken(literal.Token.ValueText))
                    {
                        constants[variable.Identifier.Text] = literal.Token.ValueText;
                        found.TryAdd(literal.Token.ValueText, (variable.Identifier.Text, [], Where(variable)));
                    }
                }
            }
        }

        // Classes that declare or use the protocol constants, or make the connections: only their literal words count.
        var connecting = ConnectingTypes(index);
        var protocolClasses = index.Trees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            .Where(type => type.DescendantNodes().Any(n =>
                (n is IdentifierNameSyntax id && constants.ContainsKey(id.Identifier.Text)) ||
                (n is ObjectCreationExpressionSyntax c && connecting.Contains(TypeName(c.Type)))))
            .ToHashSet();
        foreach (var tree in index.Trees)
        {
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                string? text = node switch
                {
                    IdentifierNameSyntax id when constants.TryGetValue(id.Identifier.Text, out var value) && id.Parent is not VariableDeclaratorSyntax => value,
                    LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) && IsToken(literal.Token.ValueText) && literal.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } } => literal.Token.ValueText,
                    _ => null,
                };
                if (text is null)
                {
                    continue;
                }

                if (node is LiteralExpressionSyntax && node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is var owner && (owner is null || !protocolClasses.Contains(owner)))
                {
                    continue; // Capitalized words in camera or UI code are not protocol words.
                }

                var direction = UseDirection(index, (ExpressionSyntax)node, connecting, node is LiteralExpressionSyntax);
                if (direction == MessageDirection.Unknown && node is LiteralExpressionSyntax)
                {
                    continue; // A stray capitalized literal (a log tag, a key) is not taken for a protocol word.
                }

                if (!found.TryGetValue(text, out var entry))
                {
                    entry = (null, [], Where(node));
                    found[text] = entry;
                }

                if (direction != MessageDirection.Unknown)
                {
                    entry.Directions.Add(direction);
                }
            }
        }

        return found.Select(f => new MessageFinding(f.Key, f.Value.Name, f.Value.Directions, f.Value.Where))
            .Where(m => m.Directions.Count > 0 || m.Name is not null)
            .OrderBy(m => m.Where.File, StringComparer.Ordinal).ThenBy(m => m.Where.Line)
            .ToList();
    }

    private static bool IsToken(string text) => text.Length is >= 2 and <= 40 && Token().IsMatch(text);

    [GeneratedRegex("^(ok|ng|expect|wait|reply|response|ack|answer|result)|(Ok|Ng|Token|Reply|Response|Ack|Expected)$")]
    private static partial Regex ReceiveParameter();

    [GeneratedRegex("^(send|command|cmd|request|req|payload)|(Command|Request)$", RegexOptions.IgnoreCase)]
    private static partial Regex SendParameter();

    // The name of the parameter an argument is passed to, when the method or constructor is in the analyzed source.
    private static string? ParameterName(Index index, ArgumentSyntax argument)
    {
        if (argument.Parent is not ArgumentListSyntax list)
        {
            return null;
        }

        var name = list.Parent switch
        {
            InvocationExpressionSyntax invocation => MethodName(invocation),
            ObjectCreationExpressionSyntax creation => TypeName(creation.Type),
            _ => null,
        };
        var position = list.Arguments.IndexOf(argument);
        var declaration = name is null ? null : index.Methods.GetValueOrDefault(name, []).FirstOrDefault(m => m.ParameterList.Parameters.Count == list.Arguments.Count);
        return argument.NameColon?.Name.Identifier.Text ?? declaration?.ParameterList.Parameters[position].Identifier.Text;
    }

    // True when a receiver is a field or variable holding a connection, such as _tcpMain = new RobotTCPClient(...).
    private static bool IsConnection(Index index, ExpressionSyntax receiver, HashSet<string> connecting) =>
        LastName(receiver) is { } name &&
        index.Assignments.GetValueOrDefault(name, []).Select(a => a.Right).Concat(index.Fields.GetValueOrDefault(name, []))
            .Any(v => v is ObjectCreationExpressionSyntax c && connecting.Contains(TypeName(c.Type)));

    private static MessageDirection UseDirection(Index index, ExpressionSyntax use, HashSet<string> connecting, bool isLiteral)
    {
        foreach (var ancestor in use.Ancestors())
        {
            switch (ancestor)
            {
                case ArgumentSyntax argument when ParameterName(index, argument) is { } parameter:
                    if (ReceiveParameter().IsMatch(parameter))
                    {
                        return MessageDirection.ProgramReceives;
                    }

                    if (SendParameter().IsMatch(parameter))
                    {
                        return MessageDirection.ProgramSends;
                    }

                    break;
                case CaseSwitchLabelSyntax or ConstantPatternSyntax:
                    return MessageDirection.ProgramReceives;
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression):
                    return MessageDirection.ProgramReceives;
                case InvocationExpressionSyntax invocation when MethodName(invocation) is { } name:
                    if (Regex.IsMatch(name, "^(Equals|StartsWith|EndsWith|Contains|Wait|Expect|Is)", RegexOptions.IgnoreCase) && invocation.ArgumentList.Span.Contains(use.Span))
                    {
                        return MessageDirection.ProgramReceives;
                    }

                    // A literal counts as sent only through a connection; a settings write such as INI.Write("CAMERA", ...) does not.
                    if (Regex.IsMatch(name, "^(Send|Write|Transmit|Reply)", RegexOptions.IgnoreCase) && invocation.ArgumentList.Span.Contains(use.Span) &&
                        (!isLiteral || (invocation.Expression is MemberAccessExpressionSyntax target && IsConnection(index, target.Expression, connecting))))
                    {
                        return MessageDirection.ProgramSends;
                    }

                    break;
                case MethodDeclarationSyntax method when Regex.IsMatch(method.Identifier.Text, "^Build", RegexOptions.IgnoreCase):
                    return MessageDirection.ProgramSends;
                case MemberDeclarationSyntax or StatementSyntax when ancestor is not ExpressionStatementSyntax and not ReturnStatementSyntax and not LocalDeclarationStatementSyntax and not IfStatementSyntax:
                    return MessageDirection.Unknown;
            }
        }

        return MessageDirection.Unknown;
    }

    // A heartbeat: the program sends PING and waits for PONG, so the device answers by itself.
    private static IReadOnlyList<(string When, string Send)> FindReplies(IReadOnlyList<MessageFinding> messages)
    {
        var ping = messages.FirstOrDefault(m => m.Directions.Contains(MessageDirection.ProgramSends) && m.Text.Contains("PING", StringComparison.Ordinal));
        var pong = messages.FirstOrDefault(m => m.Directions.Contains(MessageDirection.ProgramReceives) && m.Text.Contains("PONG", StringComparison.Ordinal));
        return ping is not null && pong is not null ? [(ping.Text, pong.Text)] : [];
    }

    // ---- forms ----

    // Classes that open a TCP connection, directly or by creating one that does.
    private static HashSet<string> ConnectingTypes(Index index)
    {
        var types = new HashSet<string>(StringComparer.Ordinal) { "TcpClient", "TcpListener" };
        var classes = index.Trees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()).ToList();
        for (var round = 0; round < 4; round++)
        {
            foreach (var type in classes)
            {
                if (!types.Contains(type.Identifier.Text) && type.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(c => types.Contains(TypeName(c.Type))))
                {
                    types.Add(type.Identifier.Text);
                }
            }
        }

        return types;
    }

    // A button handler starts the connection when it, or a method of its own class it calls, creates a connecting class.
    private static bool StartsConnection(Index index, MethodDeclarationSyntax handler, HashSet<string> types, int depth = 0)
    {
        if (handler.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(c => types.Contains(TypeName(c.Type))))
        {
            return true;
        }

        if (depth >= 2 || handler.Parent is not ClassDeclarationSyntax owner)
        {
            return false;
        }

        foreach (var call in handler.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression is IdentifierNameSyntax))
        {
            var callee = owner.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.Text == MethodName(call) && m != handler);
            if (callee is not null && StartsConnection(index, callee, types, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<ControlFinding> FindControls(Index index)
    {
        var connecting = ConnectingTypes(index);
        var controls = new List<ControlFinding>();
        foreach (var tree in index.Trees.Where(t => t.FilePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (assignment.Left is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } field && assignment.Right is ObjectCreationExpressionSyntax creation)
                {
                    var kind = TypeName(creation.Type);
                    var name = field.Name.Identifier.Text;
                    var clickable = tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                        .Any(a => a.IsKind(SyntaxKind.AddAssignmentExpression) && a.Left is MemberAccessExpressionSyntax { Name.Identifier.Text: "Click", Expression: MemberAccessExpressionSyntax c } && c.Name.Identifier.Text == name);
                    if (kind is "Button" or "TextBox" or "RichTextBox" or "ListBox" or "CheckBox" or "ComboBox" or "Label" || clickable)
                    {
                        var text = tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                            .FirstOrDefault(a => a.Left is MemberAccessExpressionSyntax { Name.Identifier.Text: "Text", Expression: MemberAccessExpressionSyntax owner } && owner.Name.Identifier.Text == name)?
                            .Right is LiteralExpressionSyntax literal ? literal.Token.ValueText : null;
                        var handler = tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                            .Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression) && a.Left is MemberAccessExpressionSyntax { Name.Identifier.Text: "Click", Expression: MemberAccessExpressionSyntax clicked } && clicked.Name.Identifier.Text == name)
                            .Select(a => a.Right is ObjectCreationExpressionSyntax { ArgumentList.Arguments: [var target] } ? LastName(target.Expression) : LastName(a.Right))
                            .FirstOrDefault(h => h is not null);
                        var starts = handler is not null &&
                            index.Methods.GetValueOrDefault(handler, []).OfType<MethodDeclarationSyntax>().Any(m => StartsConnection(index, m, connecting));
                        controls.Add(new ControlFinding(name, kind, text, Where(assignment), starts));
                    }
                }
            }
        }

        return controls;
    }

    // ---- vendor libraries ----

    private static readonly (string Pattern, string Family, string Support, bool Supported)[] Families =
    [
        ("^cdio", "Contec DIO (API-DIO)", "vv cdio install + io.virtual", true),
        ("^Act(Utl|Prog)Type|MXComponent|ActMulti", "MELSEC MX Component", "vv mx install", true),
        ("^DVPCamera", "Do3think DVP2", "Settings > DVP image substitution / vv dvp install --frames <images>", true),
        ("^mc2xxstd|^ssc", "Mitsubishi SSCNET motion", "-", false),
        ("^AXL|^AXT|Ajinextek", "Ajinextek motion (AXL)", "-", false),
        ("FLImaging", "FLImaging vision", "-", false),
        ("Cognex|VisionPro|ViDi", "Cognex VisionPro / ViDi", "-", false),
        // The .NET classes are replaced by VirtualVision's; a program calling Sapera's C/C++ API directly is not covered.
        ("^DALSA\\.SaperaLT\\.SapClassBasic$", "Teledyne DALSA Sapera (.NET)", "vv sapera install --frames <images>", true),
        ("DALSA|Sapera", "Teledyne DALSA Sapera", "-", false),
        // The .NET wrapper is replaced by VirtualVision's; a program calling librealsense (realsense2.dll) itself is not covered.
        ("^Intel\\.RealSense$", "Intel RealSense (.NET wrapper)", "vv realsense install --frames <images>", true),
        ("realsense", "Intel RealSense (librealsense)", "-", false),
        ("Basler|Pylon", "Basler pylon", "-", false),
        ("PhoXi|Photoneo", "Photoneo PhoXi", "-", false),
        ("onnxruntime", "ONNX Runtime (not hardware)", "-", true),
        ("EziMOTION|Fastech", "Fastech Ezi-MOTION (motion)", "-", false),
    ];

    [GeneratedRegex(@"^(kernel32|user32|gdi32|advapi32|shell32|ole32|oleaut32|comctl32|comdlg32|winmm|ntdll|ws2_32|winspool|version|msvcrt|shlwapi|dwmapi|uxtheme|psapi|setupapi|iphlpapi)(\.dll)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SystemLibraries();

    private static IReadOnlyList<NativeFinding> FindNatives(string root, Index index)
    {
        var found = new Dictionary<string, NativeFinding>(StringComparer.OrdinalIgnoreCase);
        void Add(string library, SourceLocation where)
        {
            if (found.ContainsKey(library) || SystemLibraries().IsMatch(library))
            {
                return;
            }

            var stem = Regex.Replace(library, @"\.(dll|exe|lib)$", string.Empty, RegexOptions.IgnoreCase);
            var family = Families.FirstOrDefault(f => Regex.IsMatch(stem, f.Pattern, RegexOptions.IgnoreCase));
            found[library] = family.Family is null
                ? new NativeFinding(library, "?", "-", false, where)
                : new NativeFinding(library, family.Family, family.Support, family.Supported, where);
        }

        foreach (var tree in index.Trees)
        {
            foreach (var attribute in tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>())
            {
                if (TypeName(attribute.Name) is "DllImport" or "DllImportAttribute" or "LibraryImport" &&
                    attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax literal)
                {
                    Add(literal.Token.ValueText, Where(attribute));
                }
            }
        }

        foreach (var project in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Where(f => !IsBuildOutput(root, f)))
        {
            XDocument document;
            try
            {
                document = XDocument.Load(project, LoadOptions.SetLineInfo);
            }
            catch (System.Xml.XmlException)
            {
                continue;
            }

            foreach (var reference in document.Descendants().Where(e => e.Name.LocalName is "Reference" or "COMReference" or "PackageReference"))
            {
                var include = reference.Attribute("Include")?.Value.Split(',')[0];
                if (string.IsNullOrEmpty(include) || include.StartsWith("System", StringComparison.Ordinal) || include.StartsWith("Microsoft", StringComparison.Ordinal))
                {
                    continue;
                }

                var line = ((System.Xml.IXmlLineInfo)reference).LineNumber;
                if (Families.Any(f => Regex.IsMatch(include, f.Pattern, RegexOptions.IgnoreCase)))
                {
                    Add(include, new SourceLocation(Path.GetRelativePath(root, project), line));
                }
            }
        }

        return found.Values.OrderBy(n => n.Where.File, StringComparer.Ordinal).ThenBy(n => n.Where.Line).ToList();
    }
}
