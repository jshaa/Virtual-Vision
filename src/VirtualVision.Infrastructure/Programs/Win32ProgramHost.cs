using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace VirtualVision.Infrastructure.Programs;

/// <summary>
/// Operates target programs through window messages, as a person at the keyboard would, without changing them. Works with
/// WinForms, MFC and other programs built on standard Windows controls, 32-bit or 64-bit. Messages it records in the trace
/// are Korean and never translated, like the rest of the trace.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32ProgramHost : IProgramHost
{
    private const uint CallTimeoutMs = 3000;
    private const int ControlNameChars = 512;
    private static readonly Lazy<uint> GetControlNameMessage = new(() => NativeMethods.RegisterWindowMessage("WM_GETCONTROLNAME"));

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _programs = new(StringComparer.Ordinal);

    static Win32ProgramHost() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <inheritdoc />
    public bool CallsMayBlock => true;

    /// <inheritdoc />
    public IReadOnlyList<ProgramInfo> Running
    {
        get
        {
            lock (_gate)
            {
                return _programs.Values.Where(e => !HasExited(e.Process)).Select(e => new ProgramInfo(e.Name, e.Process.Id, e.Path)).ToList();
            }
        }
    }

    /// <inheritdoc />
    public event Action<string, int>? ExitedUnexpectedly;

    /// <inheritdoc />
    public event Action<string, string, string>? DialogAnswered;

    /// <inheritdoc />
    public void AnswerDialogs(string name, IReadOnlyList<DialogRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var entry = Require(name);
        entry.DialogTimer?.Dispose();
        if (rules.Count == 0)
        {
            return;
        }

        entry.DialogTimer = new Timer(_ => AnswerOnce(entry, rules), null, 0, 300);
    }

    // Looks at the program's windows other than its main one and presses the rule's button on a match. Runs on a timer
    // thread; posted clicks do not wait for the program.
    private void AnswerOnce(Entry entry, IReadOnlyList<DialogRule> rules)
    {
        if (!Monitor.TryEnter(entry.DialogGate))
        {
            return;
        }

        try
        {
            if (HasExited(entry.Process))
            {
                return;
            }

            entry.Process.Refresh();
            // While a program is still starting, Windows may call its first message box the main window; a message box
            // (#32770) is never the main window for this purpose, so it is answered like any other dialog.
            var main = entry.Process.MainWindowHandle;
            foreach (var window in NativeMethods.TopWindows(entry.Process.Id).Where(w => w != main || NativeMethods.ClassName(w) == "#32770"))
            {
                var children = NativeMethods.Children(window);
                string Read(IntPtr h)
                {
                    try
                    {
                        return Text(h, "dialog");
                    }
                    catch (ProgramControlException)
                    {
                        return string.Empty;
                    }
                }

                var texts = children.Select(Read).Prepend(Read(window)).ToList();
                var all = string.Join(" ", texts);
                foreach (var rule in rules)
                {
                    if (rule.Contains.Length == 0 || !all.Contains(rule.Contains, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var button = children.FirstOrDefault(c => string.Equals(Normalize(Read(c)), Normalize(rule.Click), StringComparison.OrdinalIgnoreCase));
                    if (button != IntPtr.Zero && NativeMethods.PostMessage(button, NativeMethods.BmClick, IntPtr.Zero, IntPtr.Zero))
                    {
                        DialogAnswered?.Invoke(entry.Name, texts.FirstOrDefault(t => t.Length > 0) ?? string.Empty, rule.Click);
                        break;
                    }
                }
            }
        }
        finally
        {
            Monitor.Exit(entry.DialogGate);
        }
    }

    /// <inheritdoc />
    public int Launch(string name, string path, string? arguments, string? workingDirectory, IReadOnlyDictionary<string, string?>? environment = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Find(name) is not null)
        {
            Stop(name, force: true, waitMs: 3000);
        }

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new ProgramControlException($"실행 파일이 없습니다: {fullPath}");
        }

        var directory = string.IsNullOrEmpty(workingDirectory) ? Path.GetDirectoryName(fullPath)! : Path.GetFullPath(workingDirectory);
        Process process;
        try
        {
            var start = new ProcessStartInfo(fullPath)
            {
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = directory,
                UseShellExecute = false,
            };
            ApplyEnvironment(start.Environment, environment);
            process = Process.Start(start) ?? throw new ProgramControlException($"프로그램을 시작하지 못했습니다: {fullPath}");
        }
        catch (Win32Exception ex)
        {
            throw new ProgramControlException($"프로그램을 시작하지 못했습니다: {fullPath} ({ex.Message})", ex);
        }

        var entry = new Entry(name, process, fullPath, directory);
        lock (_gate)
        {
            _programs[name] = entry;
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            if (!entry.Stopping)
            {
                ExitedUnexpectedly?.Invoke(name, ExitCode(process));
            }
        };
        return process.Id;
    }

    /// <summary>
    /// Applies a launch's environment changes to a copy of this process's environment: <c>%NAME%</c> in a value is expanded
    /// from this process's environment, and a null value removes the variable.
    /// </summary>
    /// <param name="target">The environment the program will get, as <see cref="ProcessStartInfo.Environment"/> gives it.</param>
    /// <param name="changes">The changes, or null for none.</param>
    public static void ApplyEnvironment(IDictionary<string, string?> target, IReadOnlyDictionary<string, string?>? changes)
    {
        ArgumentNullException.ThrowIfNull(target);
        foreach (var (key, value) in changes ?? new Dictionary<string, string?>())
        {
            if (value is null)
            {
                target.Remove(key);
            }
            else
            {
                target[key] = Environment.ExpandEnvironmentVariables(value);
            }
        }
    }

    /// <inheritdoc />
    public ProgramState GetState(string name)
    {
        if (Find(name) is not { } entry)
        {
            return default;
        }

        var process = entry.Process;
        if (HasExited(process))
        {
            return new ProgramState(process.Id, false, true, ExitCode(process));
        }

        process.Refresh();
        // Windows does not always name a main window (a form without a title, for one), so any visible top-level window
        // counts, except a message box (#32770): a startup error box is not the program being ready.
        var hasWindow = process.MainWindowHandle != IntPtr.Zero ||
            NativeMethods.TopWindows(process.Id).Any(w => NativeMethods.ClassName(w) != "#32770");
        return new ProgramState(process.Id, hasWindow, false, null);
    }

    /// <inheritdoc />
    public void Click(string name, string control)
    {
        var window = FindControl(Require(name), control);
        if (!NativeMethods.IsWindowEnabled(window))
        {
            throw new ProgramControlException($"비활성화된 컨트롤입니다: {control}");
        }

        // Posted, not sent: a click handler that opens a modal dialog would otherwise hold this call until it closes.
        // A button takes BM_CLICK. Anything else used as a button (a WinForms Panel or PictureBox with a Click handler, a
        // custom control) ignores it, so it gets a left press and release at its center, as a mouse would send.
        bool posted;
        if (NativeMethods.ClassName(window).Contains("BUTTON", StringComparison.OrdinalIgnoreCase))
        {
            posted = NativeMethods.PostMessage(window, NativeMethods.BmClick, IntPtr.Zero, IntPtr.Zero);
        }
        else
        {
            // WinForms raises Click on the release only when the control is the window under that point on screen, so
            // the press goes to the deepest control there (a picture or label inside a panel button) and the program's
            // window is brought to the front first if another window covers it.
            NativeMethods.GetWindowRect(window, out var rect);
            var point = new NativeMethods.Point { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
            bool Inside(IntPtr hit) => hit == window || NativeMethods.IsChild(window, hit);
            var hit = NativeMethods.WindowFromPoint(point);
            if (!Inside(hit))
            {
                NativeMethods.BringToFront(NativeMethods.GetAncestor(window, NativeMethods.GaRoot));
                hit = NativeMethods.WindowFromPoint(point);
            }

            var target = Inside(hit) ? hit : window;
            NativeMethods.ScreenToClient(target, ref point);
            var at = (IntPtr)(((point.Y & 0xFFFF) << 16) | (point.X & 0xFFFF));
            posted = NativeMethods.PostMessage(target, NativeMethods.WmLButtonDown, NativeMethods.MkLButton, at)
                && NativeMethods.PostMessage(target, NativeMethods.WmLButtonUp, IntPtr.Zero, at);
        }

        if (!posted)
        {
            throw new ProgramControlException($"클릭을 보낼 수 없습니다: {control}");
        }
    }

    /// <inheritdoc />
    public void SetText(string name, string control, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var window = FindControl(Require(name), control);
        if (NativeMethods.SendMessageTimeout(window, NativeMethods.WmSetText, IntPtr.Zero, text, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out _) == IntPtr.Zero)
        {
            throw new ProgramControlException($"입력에 응답하지 않습니다: {control}");
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ReadNewLogLines(string name, LogSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var entry = Require(name);
        if (source.Control is { } control)
        {
            var lines = ReadLines(FindControl(entry, control), control);
            lock (_gate)
            {
                var previous = entry.Screens.GetValueOrDefault(source.Key, []);
                entry.Screens[source.Key] = lines;
                return LogFollower.NewLines(previous, lines);
            }
        }

        if (string.IsNullOrEmpty(source.File))
        {
            throw new ProgramControlException("로그 위치(control 또는 file)가 없습니다.");
        }

        FileLogFollower follower;
        lock (_gate)
        {
            if (!entry.Files.TryGetValue(source.Key, out follower!))
            {
                var path = Path.IsPathRooted(source.File) ? source.File : Path.Combine(entry.WorkingDirectory, source.File);
                follower = new FileLogFollower(path, ResolveEncoding(source.Encoding));
                entry.Files[source.Key] = follower;
            }
        }

        try
        {
            return follower.ReadNew();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProgramControlException($"로그 파일을 읽을 수 없습니다: {source.File} ({ex.Message})", ex);
        }
    }

    /// <inheritdoc />
    public bool Stop(string name, bool force, int waitMs)
    {
        if (Find(name) is not { } entry)
        {
            return true;
        }

        entry.Stopping = true;
        entry.DialogTimer?.Dispose();
        var process = entry.Process;
        if (!HasExited(process))
        {
            process.CloseMainWindow();
            if (!process.WaitForExit(Math.Max(0, waitMs)))
            {
                if (!force)
                {
                    entry.Stopping = false; // Still running: an unexpected exit later is reported again.
                    return false;
                }

                try
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // Already gone.
                }

                Forget(entry);
                return false;
            }
        }

        Forget(entry);
        return true;
    }

    /// <summary>Ends every program still running.</summary>
    public void Dispose()
    {
        List<string> names;
        lock (_gate)
        {
            names = [.. _programs.Keys];
        }

        foreach (var name in names)
        {
            Stop(name, force: true, waitMs: 3000);
        }
    }

    /// <summary>The visible top-level windows of a started program, main window first, for screenshots.</summary>
    /// <param name="name">The program.</param>
    /// <returns>The windows; empty when the program is not running.</returns>
    public IReadOnlyList<IntPtr> Windows(string name)
    {
        if (Find(name) is not { } entry || HasExited(entry.Process))
        {
            return [];
        }

        entry.Process.Refresh();
        var main = entry.Process.MainWindowHandle;
        var windows = NativeMethods.TopWindows(entry.Process.Id);
        windows.Sort((a, b) => (b == main).CompareTo(a == main));
        return windows;
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static int ExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static Encoding ResolveEncoding(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return new UTF8Encoding(false);
        }

        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (ArgumentException ex)
        {
            throw new ProgramControlException($"알 수 없는 인코딩입니다: {name}", ex);
        }
    }

    private static string Normalize(string text) => text.Replace("&", string.Empty, StringComparison.Ordinal).Trim();

    private static string Text(IntPtr window, string control)
    {
        if (NativeMethods.SendMessageTimeout(window, NativeMethods.WmGetTextLength, IntPtr.Zero, IntPtr.Zero, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out var length) == IntPtr.Zero)
        {
            throw new ProgramControlException($"응답하지 않습니다: {control}");
        }

        var text = new StringBuilder((int)length + 1);
        NativeMethods.SendMessageTimeout(window, NativeMethods.WmGetText, text.Capacity, text, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out _);
        return text.ToString();
    }

    private static IReadOnlyList<string> ReadLines(IntPtr window, string control)
    {
        if (!NativeMethods.ClassName(window).Contains("LISTBOX", StringComparison.OrdinalIgnoreCase))
        {
            return LogFollower.SplitLines(Text(window, control));
        }

        if (NativeMethods.SendMessageTimeout(window, NativeMethods.LbGetCount, IntPtr.Zero, IntPtr.Zero, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out var count) == IntPtr.Zero)
        {
            throw new ProgramControlException($"응답하지 않습니다: {control}");
        }

        var lines = new List<string>((int)count);
        for (var i = 0; i < (int)count; i++)
        {
            NativeMethods.SendMessageTimeout(window, NativeMethods.LbGetTextLen, i, IntPtr.Zero, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out var length);
            var item = new StringBuilder(Math.Max(1, (int)length + 1));
            NativeMethods.SendMessageTimeout(window, NativeMethods.LbGetText, i, item, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out _);
            lines.Add(item.ToString());
        }

        return lines;
    }

    // WinForms answers this registered message with Control.Name, the name a programmer gave the control in the designer.
    // The answer is written into a buffer in the target's memory, so the buffer is allocated there.
    private static string ControlName(IntPtr window, int processId)
    {
        var process = NativeMethods.OpenProcess(NativeMethods.ProcessVmOperation | NativeMethods.ProcessVmRead | NativeMethods.ProcessVmWrite, false, processId);
        if (process == IntPtr.Zero)
        {
            return string.Empty;
        }

        var bytes = (UIntPtr)(ControlNameChars * 2);
        var buffer = NativeMethods.VirtualAllocEx(process, IntPtr.Zero, bytes, NativeMethods.MemCommit | NativeMethods.MemReserve, NativeMethods.PageReadWrite);
        try
        {
            if (buffer == IntPtr.Zero ||
                NativeMethods.SendMessageTimeout(window, GetControlNameMessage.Value, ControlNameChars, buffer, NativeMethods.SmtoAbortIfHung, CallTimeoutMs, out var written) == IntPtr.Zero ||
                (long)written <= 0)
            {
                return string.Empty;
            }

            var copy = new byte[ControlNameChars * 2];
            if (!NativeMethods.ReadProcessMemory(process, buffer, copy, bytes, out _))
            {
                return string.Empty;
            }

            var text = Encoding.Unicode.GetString(copy);
            var end = text.IndexOf('\0', StringComparison.Ordinal);
            return end >= 0 ? text[..end] : text;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NativeMethods.VirtualFreeEx(process, buffer, UIntPtr.Zero, NativeMethods.MemRelease);
            }

            NativeMethods.CloseHandle(process);
        }
    }

    private static IntPtr FindControl(Entry entry, string selector)
    {
        ArgumentException.ThrowIfNullOrEmpty(selector);
        if (HasExited(entry.Process))
        {
            throw new ProgramControlException($"프로그램이 종료되어 조작할 수 없습니다: {entry.Name}");
        }

        var tops = NativeMethods.TopWindows(entry.Process.Id);
        var candidates = tops.SelectMany(top => NativeMethods.Children(top).Prepend(top)).Where(NativeMethods.IsWindowVisible).ToList();

        if (selector.StartsWith("name:", StringComparison.Ordinal))
        {
            var wanted = selector["name:".Length..];
            foreach (var window in candidates)
            {
                if (string.Equals(ControlName(window, entry.Process.Id), wanted, StringComparison.Ordinal))
                {
                    return window;
                }
            }
        }
        else if (selector.StartsWith("class:", StringComparison.Ordinal))
        {
            var spec = selector["class:".Length..];
            var hash = spec.LastIndexOf('#');
            var className = hash >= 0 ? spec[..hash] : spec;
            var index = hash >= 0 && int.TryParse(spec[(hash + 1)..], out var n) ? n : 1;
            var matches = candidates.Where(w => NativeMethods.ClassName(w).Contains(className, StringComparison.OrdinalIgnoreCase)).ToList();
            if (index >= 1 && index <= matches.Count)
            {
                return matches[index - 1];
            }
        }
        else
        {
            var wanted = Normalize(selector.StartsWith("text:", StringComparison.Ordinal) ? selector["text:".Length..] : selector);
            foreach (var window in candidates)
            {
                if (string.Equals(Normalize(Text(window, selector)), wanted, StringComparison.Ordinal))
                {
                    return window;
                }
            }
        }

        throw new ProgramControlException($"컨트롤을 찾을 수 없습니다: {selector}");
    }

    private Entry Require(string name) =>
        Find(name) ?? throw new ProgramControlException($"시작하지 않은 프로그램입니다: {name}");

    private Entry? Find(string name)
    {
        lock (_gate)
        {
            return _programs.GetValueOrDefault(name);
        }
    }

    private void Forget(Entry entry)
    {
        lock (_gate)
        {
            if (_programs.TryGetValue(entry.Name, out var current) && ReferenceEquals(current, entry))
            {
                _programs.Remove(entry.Name);
            }
        }

        entry.Process.Dispose();
    }

    private sealed class Entry(string name, Process process, string path, string workingDirectory)
    {
        public string Name { get; } = name;

        public Process Process { get; } = process;

        public string Path { get; } = path;

        public string WorkingDirectory { get; } = workingDirectory;

        public volatile bool Stopping;

        public Timer? DialogTimer { get; set; }

        public object DialogGate { get; } = new();

        public Dictionary<string, IReadOnlyList<string>> Screens { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, FileLogFollower> Files { get; } = new(StringComparer.Ordinal);
    }
}
