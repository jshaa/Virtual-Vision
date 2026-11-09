namespace VirtualVision.Infrastructure.Hosting;

/// <summary>
/// Finds files shipped with the product: documents, notices and samples. An install keeps them next to the executable
/// (docs/ko, docs/en, samples, THIRD-PARTY-NOTICES.txt, see build/publish.ps1); a developer build finds them in the
/// repository instead, so both behave the same.
/// </summary>
public sealed class ProductFiles
{
    /// <summary>Creates the finder.</summary>
    /// <param name="installDirectory">The folder holding the executable.</param>
    public ProductFiles(string installDirectory)
    {
        InstallDirectory = installDirectory;
        RepositoryRoot = FindRepository(installDirectory);
    }

    /// <summary>The folder holding the executable.</summary>
    public string InstallDirectory { get; }

    /// <summary>The source repository, for developer builds. Null in an install.</summary>
    public string? RepositoryRoot { get; }

    /// <summary>The finder for the running application.</summary>
    /// <returns>The finder.</returns>
    public static ProductFiles ForThisApplication() => new(AppContext.BaseDirectory);

    /// <summary>Finds a document in the given language, falling back to the other language.</summary>
    /// <param name="name">The document name without extension, such as 03-user-guide.</param>
    /// <param name="language">ko or en.</param>
    /// <returns>The file, HTML preferred, or null when it is not shipped.</returns>
    public string? Document(string name, string language)
    {
        var other = language == "en" ? "ko" : "en";
        return FirstExisting(Candidates(name, language).Concat(Candidates(name, other)));
    }

    /// <summary>The open source notices.</summary>
    /// <returns>The file, or null when missing.</returns>
    public string? ThirdPartyNotices() => FirstExisting(Rooted("THIRD-PARTY-NOTICES.txt"));

    /// <summary>
    /// The terms of use for a build's channel in a language, falling back to the other language: test builds use
    /// legal/test-terms.*.txt, release builds legal/terms.*.txt. A build never shows another channel's terms.
    /// </summary>
    /// <param name="channel">The build's channel, see <see cref="ProductInfo.Channel"/>.</param>
    /// <param name="language">ko or en.</param>
    /// <returns>The file, or null when that channel has none.</returns>
    public string? Terms(string channel, string language)
    {
        var name = TermsName(channel);
        var other = language == "en" ? "ko" : "en";
        return FirstExisting(Rooted(Path.Combine("legal", $"{name}.{language}.txt")).Concat(Rooted(Path.Combine("legal", $"{name}.{other}.txt"))));
    }

    /// <summary>The file name stem of a channel's terms of use.</summary>
    /// <param name="channel">The build's channel.</param>
    /// <returns>test-terms for test builds, terms for every other channel.</returns>
    public static string TermsName(string channel) =>
        string.Equals(channel, ProductInfo.TestChannel, StringComparison.OrdinalIgnoreCase) ? "test-terms" : "terms";

    /// <summary>The sample projects shipped with the product.</summary>
    /// <returns>Project files, sorted by path.</returns>
    public IReadOnlyList<string> SampleProjects()
    {
        var directory = Rooted("samples").FirstOrDefault(Directory.Exists);
        return directory is null
            ? []
            : Directory.EnumerateFiles(directory, "*.vvproj", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IEnumerable<string> Candidates(string name, string language)
    {
        yield return Path.Combine(InstallDirectory, "docs", language, name + ".html");
        yield return Path.Combine(InstallDirectory, "docs", language, name + ".md");
        if (RepositoryRoot is not null)
        {
            yield return language == "ko"
                ? Path.Combine(RepositoryRoot, "docs", name + ".md")
                : Path.Combine(RepositoryRoot, "docs", language, name + ".md");
        }
    }

    private IEnumerable<string> Rooted(string relative)
    {
        yield return Path.Combine(InstallDirectory, relative);
        if (RepositoryRoot is not null)
        {
            yield return Path.Combine(RepositoryRoot, relative);
        }
    }

    private static string? FirstExisting(IEnumerable<string> candidates) =>
        candidates.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));

    private static string? FindRepository(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "VirtualVision.sln")))
            {
                return directory.FullName;
            }
        }

        return null;
    }
}
