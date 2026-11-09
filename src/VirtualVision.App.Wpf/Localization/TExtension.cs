using System.Windows.Markup;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Localization;

/// <summary>
/// Translated text in XAML: <c>Content="{l:T '새로 만들기'}"</c>. The language is fixed at startup, so the text is
/// resolved once when the element loads.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    /// <summary>Creates the extension.</summary>
    /// <param name="text">The Korean text.</param>
    public TExtension(string text)
    {
        Text = text;
    }

    /// <summary>The Korean text.</summary>
    [ConstructorArgument("text")]
    public string Text { get; set; }

    /// <inheritdoc />
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Text);
}
