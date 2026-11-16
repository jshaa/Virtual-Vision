namespace VirtualVision.Infrastructure.Programs;

/// <summary>Where a target program writes the log a scenario waits on.</summary>
/// <param name="Control">A control showing the log, such as a text box or list box (see <see cref="IProgramHost.Click"/> for selectors).</param>
/// <param name="File">A log file, relative to the program's working directory when not rooted.</param>
/// <param name="Encoding">The file's text encoding, such as "utf-8" or "ks_c_5601-1987". UTF-8 when null.</param>
public sealed record LogSource(string? Control, string? File, string? Encoding = null)
{
    /// <summary>A stable key for this source, for keeping a reading position per source.</summary>
    public string Key => Control is not null ? "control:" + Control : "file:" + File;
}

/// <summary>
/// A message box the program under test may show that a test should answer by itself, such as a missing camera or license
/// notice: when a window of the program other than its main window shows the text, its button is pressed.
/// </summary>
public sealed class DialogRule
{
    /// <summary>Text the dialog shows, in its title or any of its controls.</summary>
    public string Contains { get; set; } = string.Empty;

    /// <summary>The button to press, by its text (the &amp; of a mnemonic is ignored).</summary>
    public string Click { get; set; } = string.Empty;
}

/// <summary>How a target program is doing.</summary>
/// <param name="ProcessId">Its process id, or 0 before it starts.</param>
/// <param name="HasWindow">True once it shows a main window, which is taken to mean it has finished starting.</param>
/// <param name="Exited">True once the process has ended.</param>
/// <param name="ExitCode">The exit code, once it has ended.</param>
public readonly record struct ProgramState(int ProcessId, bool HasWindow, bool Exited, int? ExitCode);

/// <summary>A target program started by a scenario.</summary>
/// <param name="Name">The name the scenario gave it.</param>
/// <param name="ProcessId">Its process id.</param>
/// <param name="Path">The executable.</param>
public sealed record ProgramInfo(string Name, int ProcessId, string Path);

/// <summary>A target program could not be operated, such as a control that is not on screen.</summary>
public sealed class ProgramControlException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ProgramControlException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What went wrong, recorded in the trace as is.</param>
    public ProgramControlException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public ProgramControlException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Starts and operates the program under test (the customer's vision or line-control program) for scenario steps:
/// launch, press buttons, type into fields, read its log, close it. Target programs are real processes, so scenarios that
/// use them run in real time only and are outside the determinism guarantee.
/// </summary>
public interface IProgramHost : IDisposable
{
    /// <summary>
    /// True when calls may block for a while, such as on a busy target window. The scenario runner then makes them off the
    /// engine thread so devices keep answering. Test doubles that answer at once return false.
    /// </summary>
    bool CallsMayBlock { get; }

    /// <summary>The programs started so far that have not been stopped, for evidence collection.</summary>
    IReadOnlyList<ProgramInfo> Running { get; }

    /// <summary>Raised from any thread when a started program ends without being stopped through <see cref="Stop"/>.</summary>
    event Action<string, int>? ExitedUnexpectedly;

    /// <summary>Raised from any thread when a dialog was answered by a <see cref="DialogRule"/>: program, dialog text, button.</summary>
    event Action<string, string, string>? DialogAnswered;

    /// <summary>Answers matching dialogs of a started program from now on, until it is stopped.</summary>
    /// <param name="name">The program.</param>
    /// <param name="rules">The dialogs to answer.</param>
    void AnswerDialogs(string name, IReadOnlyList<DialogRule> rules);

    /// <summary>Starts a program under a name. A program already running under that name is stopped first.</summary>
    /// <param name="name">The scenario's name for it.</param>
    /// <param name="path">The executable.</param>
    /// <param name="arguments">Command-line arguments.</param>
    /// <param name="workingDirectory">Working directory; the executable's folder when null.</param>
    /// <param name="environment">
    /// Variables to set on top of this process's environment; <c>%NAME%</c> in a value is expanded from this process's
    /// environment, and a null value removes the variable. Null changes nothing.
    /// </param>
    /// <returns>The process id.</returns>
    /// <exception cref="ProgramControlException">The program cannot be started.</exception>
    int Launch(string name, string path, string? arguments, string? workingDirectory, IReadOnlyDictionary<string, string?>? environment = null);

    /// <summary>Reports how a program is doing.</summary>
    /// <param name="name">The scenario's name for it.</param>
    /// <returns>The state; a default state when it was never started.</returns>
    ProgramState GetState(string name);

    /// <summary>
    /// Presses a button. A control is selected by "name:txtIp" (the WinForms control name), "class:EDIT#2" (the second
    /// control whose window class contains EDIT) or its text, such as "Connect" or "text:Connect".
    /// </summary>
    /// <param name="name">The program.</param>
    /// <param name="control">The control selector.</param>
    /// <exception cref="ProgramControlException">The control is not found or does not respond.</exception>
    void Click(string name, string control);

    /// <summary>Replaces the text of a field.</summary>
    /// <param name="name">The program.</param>
    /// <param name="control">The control selector.</param>
    /// <param name="text">The new text.</param>
    /// <exception cref="ProgramControlException">The control is not found or does not respond.</exception>
    void SetText(string name, string control, string text);

    /// <summary>Returns the log lines written since the previous call for the same source. The first call returns all lines.</summary>
    /// <param name="name">The program.</param>
    /// <param name="source">The log.</param>
    /// <returns>New lines, oldest first.</returns>
    /// <exception cref="ProgramControlException">The log cannot be read.</exception>
    IReadOnlyList<string> ReadNewLogLines(string name, LogSource source);

    /// <summary>Asks a program to close as a user would, and waits for it to end.</summary>
    /// <param name="name">The program.</param>
    /// <param name="force">Ends the process when it has not closed in time.</param>
    /// <param name="waitMs">How long to wait.</param>
    /// <returns>True when the program ended by itself, false when it had to be ended or is still running.</returns>
    bool Stop(string name, bool force, int waitMs);
}
