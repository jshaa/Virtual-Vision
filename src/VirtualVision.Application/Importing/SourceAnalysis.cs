namespace VirtualVision.Application.Importing;

/// <summary>A place in the analyzed source.</summary>
/// <param name="File">Path relative to the source folder.</param>
/// <param name="Line">1-based line.</param>
public sealed record SourceLocation(string File, int Line)
{
    /// <inheritdoc />
    public override string ToString() => $"{File}:{Line}";
}

/// <summary>How sure the analysis is about a finding.</summary>
public enum Certainty
{
    /// <summary>Read directly from the code, such as a literal port number.</summary>
    Certain,

    /// <summary>Followed through settings, defaults or names, so it is likely but should be looked at.</summary>
    Likely,

    /// <summary>A guess or a placeholder: must be checked before the test means anything.</summary>
    Unverified,
}

/// <summary>Which way a protocol message goes, seen from the program under test.</summary>
public enum MessageDirection
{
    /// <summary>The program sends it; the simulated device receives it.</summary>
    ProgramSends,

    /// <summary>The program waits for it; the simulated device sends it.</summary>
    ProgramReceives,

    /// <summary>Not determined.</summary>
    Unknown,
}

/// <summary>A value followed through the code, with each place it passed.</summary>
/// <param name="Value">The value found, or null.</param>
/// <param name="Certainty">How sure the value is.</param>
/// <param name="Trail">The places followed, the use first.</param>
public sealed record TracedValue(string? Value, Certainty Certainty, IReadOnlyList<string> Trail);

/// <summary>A TCP connection the program makes or accepts.</summary>
/// <param name="Name">A short name, from a tag argument or the variable it is stored in.</param>
/// <param name="ProgramIsClient">True when the program connects out (the simulated device is the server).</param>
/// <param name="Port">The port.</param>
/// <param name="Host">Where the address comes from, so the tester knows what to point at 127.0.0.1.</param>
/// <param name="Framing">"line" or "chunk".</param>
/// <param name="FramingCertainty">How sure the framing is.</param>
/// <param name="FramingReason">Why that framing.</param>
/// <param name="Encoding">Text encoding name for the device settings.</param>
/// <param name="Where">Where the connection is created.</param>
public sealed record TcpPeerFinding(
    string Name,
    bool ProgramIsClient,
    TracedValue Port,
    TracedValue Host,
    string Framing,
    Certainty FramingCertainty,
    string FramingReason,
    string Encoding,
    SourceLocation Where)
{
    /// <summary>The fields of the binary record, when the framing is "struct".</summary>
    public IReadOnlyList<StructFieldFinding>? Fields { get; init; }
}

/// <summary>One field of a binary record, in the text TCP plugin's struct terms.</summary>
/// <param name="Name">The field name.</param>
/// <param name="Type">int8 to int64, uint8 to uint32, float32, float64 or text.</param>
/// <param name="Length">Bytes, for text.</param>
/// <param name="Default">The value the program starts the field with, when not zero.</param>
public sealed record StructFieldFinding(string Name, string Type, int Length, string? Default);

/// <summary>A PLC device the program reads or writes through MX Component.</summary>
/// <param name="Name">The name the program uses for it, such as a field holding its address.</param>
/// <param name="Address">The address, when the code gives it; the trail shows where it comes from.</param>
/// <param name="ProgramReads">True when the program reads it (the PLC side sets it).</param>
/// <param name="ProgramWrites">True when the program writes it (the PLC side waits for it).</param>
/// <param name="IniSection">The settings section the address is read from, if any.</param>
/// <param name="IniKey">The settings key the address is read from, if any.</param>
/// <param name="Where">The first access.</param>
public sealed record PlcTagFinding(string Name, TracedValue Address, bool ProgramReads, bool ProgramWrites, string? IniSection, string? IniKey, SourceLocation Where);

/// <summary>A MELSEC PLC the program talks to through MX Component.</summary>
/// <param name="Library">The MX Component class it creates.</param>
/// <param name="Tags">The devices it reads and writes.</param>
/// <param name="Station">The logical station number.</param>
/// <param name="Where">Where the MX Component object is created.</param>
public sealed record PlcFinding(string Library, IReadOnlyList<PlcTagFinding> Tags, TracedValue Station, SourceLocation Where);

/// <summary>A protocol word the program sends or waits for.</summary>
/// <param name="Text">The text.</param>
/// <param name="Name">The constant's name, if it is one.</param>
/// <param name="Directions">Every direction it was seen used in.</param>
/// <param name="Where">Where it is declared or first used.</param>
public sealed record MessageFinding(string Text, string? Name, IReadOnlySet<MessageDirection> Directions, SourceLocation Where)
{
    /// <summary>The direction to use: the one seen, or Unknown when none or both.</summary>
    public MessageDirection Direction => Directions.Count == 1 ? Directions.First() : MessageDirection.Unknown;
}

/// <summary>A control on one of the program's forms.</summary>
/// <param name="Name">The control's name in the designer.</param>
/// <param name="Kind">The control class, such as Button or TextBox.</param>
/// <param name="Text">Its text at design time.</param>
/// <param name="Where">Where it is declared.</param>
/// <param name="StartsConnection">True for a button whose click handler opens a TCP connection.</param>
public sealed record ControlFinding(string Name, string Kind, string? Text, SourceLocation Where, bool StartsConnection = false);

/// <summary>A native library or vendor SDK the program uses.</summary>
/// <param name="Library">The DLL or assembly.</param>
/// <param name="Family">What it is, such as "Contec DIO".</param>
/// <param name="Support">What VirtualVision offers for it.</param>
/// <param name="Supported">True when VirtualVision can stand in for it.</param>
/// <param name="Where">Where it is referenced.</param>
public sealed record NativeFinding(string Library, string Family, string Support, bool Supported, SourceLocation Where);

/// <summary>Everything read from a program's source.</summary>
/// <param name="Root">The source folder.</param>
/// <param name="Name">The program's name (assembly or folder).</param>
/// <param name="FileCount">C# files read.</param>
/// <param name="Peers">TCP connections.</param>
/// <param name="Messages">Protocol words.</param>
/// <param name="Replies">Messages the simulated device should answer by itself, such as a heartbeat.</param>
/// <param name="Controls">Form controls.</param>
/// <param name="Natives">Native libraries and vendor SDKs.</param>
/// <param name="Executable">The newest built executable found, if any.</param>
public sealed record SourceAnalysis(
    string Root,
    string Name,
    int FileCount,
    IReadOnlyList<TcpPeerFinding> Peers,
    IReadOnlyList<MessageFinding> Messages,
    IReadOnlyList<(string When, string Send)> Replies,
    IReadOnlyList<ControlFinding> Controls,
    IReadOnlyList<NativeFinding> Natives,
    string? Executable)
{
    /// <summary>MELSEC PLCs reached through MX Component.</summary>
    public IReadOnlyList<PlcFinding> Plcs { get; init; } = [];
}
