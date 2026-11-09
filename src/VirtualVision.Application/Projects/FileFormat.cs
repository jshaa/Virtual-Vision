using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Projects;

/// <summary>
/// Versioned file formats. Every file names its format in <c>schema</c>, such as <c>vv.project/1</c>. A file from an
/// earlier version is upgraded one version at a time before it is read, so files made with any earlier build keep
/// opening; a file from a later version is refused with a request to update the application instead of a confusing error.
/// </summary>
/// <remarks>
/// When a format changes: raise its current version, add the step from the previous version to its upgrade table, and
/// add a file of the previous version under tests/VirtualVision.Application.Tests/Formats so it stays readable for good.
/// </remarks>
public static class FileFormat
{
    /// <summary>Upgrades a file's JSON to the current version of its format, when it is older.</summary>
    /// <param name="json">The file's text.</param>
    /// <param name="path">The file, for error messages.</param>
    /// <param name="kind">The format name, such as <c>vv.project</c>.</param>
    /// <param name="currentVersion">The version this build reads.</param>
    /// <param name="upgrades">Steps keyed by the version they upgrade from. Each changes the JSON to the next version.</param>
    /// <param name="kindName">What the file is called in messages, such as 프로젝트.</param>
    /// <returns>
    /// Null when the file is already current, so the caller reads the original text and keeps exact line numbers in
    /// errors. Otherwise the upgraded JSON.
    /// </returns>
    /// <exception cref="DefinitionException">The file is of another kind, from a later version, or has no upgrade path.</exception>
    public static string? UpgradeIfOlder(string json, string path, string kind, int currentVersion, IReadOnlyDictionary<int, Action<JsonObject>> upgrades, string kindName)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(upgrades);
        var version = ReadVersion(json, path, kind, kindName);
        if (version is null || version == currentVersion)
        {
            return null;
        }

        if (version > currentVersion)
        {
            throw new DefinitionException(path, [Loc.F("이 {0} 파일은 더 새로운 VirtualVision에서 만들어졌습니다 (파일 형식 {1}, 이 버전이 읽을 수 있는 형식 {2}). VirtualVision을 최신 버전으로 업데이트하세요.", kindName, version, currentVersion)]);
        }

        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new DefinitionException(path, [Loc.T("파일의 최상위가 JSON 객체가 아닙니다.")]);
        for (var from = version.Value; from < currentVersion; from++)
        {
            if (!upgrades.TryGetValue(from, out var step))
            {
                throw new DefinitionException(path, [Loc.F("{0} 파일 형식 {1}을(를) 변환할 수 없습니다. 지원하지 않는 버전입니다.", kindName, from)]);
            }

            step(root);
            root["schema"] = Schema(kind, from + 1);
        }

        return root.ToJsonString();
    }

    /// <summary>Formats a schema name.</summary>
    /// <param name="kind">The format name.</param>
    /// <param name="version">The version.</param>
    /// <returns>Such as vv.project/1.</returns>
    public static string Schema(string kind, int version) => kind + "/" + version.ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads the version from the schema field. A file without one is treated as current, as it always was.</summary>
    private static int? ReadVersion(string json, string path, string kind, string kindName)
    {
        string? schema;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            schema = document.RootElement.EnumerateObject()
                .FirstOrDefault(p => string.Equals(p.Name, "schema", StringComparison.OrdinalIgnoreCase))
                .Value is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
        }
        catch (JsonException)
        {
            // Let the typed read report the syntax error with its line number.
            return null;
        }

        if (schema is null)
        {
            return null;
        }

        var slash = schema.LastIndexOf('/');
        if (slash <= 0 || !string.Equals(schema[..slash], kind, StringComparison.Ordinal))
        {
            throw new DefinitionException(path, [Loc.F("{0} 파일이 아닙니다 (형식: {1}).", kindName, schema)]);
        }

        return int.TryParse(schema[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0
            ? version
            : throw new DefinitionException(path, [Loc.F("{0} 파일 형식을 알 수 없습니다: {1}", kindName, schema)]);
    }
}
