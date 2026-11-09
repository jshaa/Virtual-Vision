using VirtualVision.Infrastructure.Localization;
using VirtualVision.Services;

namespace VirtualVision.ViewModels;

/// <summary>What changing the screen language means, shared by the help menu and the settings window.</summary>
public static class LanguageChange
{
    /// <summary>The value to store: ko or en as given, anything else follows Windows.</summary>
    /// <param name="language">The chosen language.</param>
    /// <returns>ko, en or auto.</returns>
    public static string Normalize(string? language) => language is Loc.Korean or Loc.English ? language : Loc.Automatic;

    /// <summary>Tells the user the language applies after a restart, in both languages so either reader understands.</summary>
    /// <param name="actions">Shows the message.</param>
    public static void AnnounceRestart(IHelpActions actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        actions.Inform(Loc.T("언어"), Loc.T("VirtualVision을 다시 시작하면 바뀐 언어로 표시됩니다.") + "\nRestart VirtualVision to apply the new language.");
    }
}
