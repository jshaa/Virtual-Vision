using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Diagnostics.Runtime;

namespace VirtualVision.Infrastructure.Programs;

/// <summary>Resource use of a process at one moment.</summary>
/// <param name="Threads">Operating-system threads.</param>
/// <param name="Handles">Open handles.</param>
/// <param name="WorkingSetMb">Physical memory in use.</param>
/// <param name="PrivateMb">Memory committed to this process alone.</param>
public readonly record struct ResourceSample(int Threads, int Handles, double WorkingSetMb, double PrivateMb);

/// <summary>
/// Evidence about a program under test, taken when a cycle fails: its managed stacks, pictures of its windows and its
/// resource use. Nothing here changes the program; the stacks are read with the process paused for a moment.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ProcessEvidence
{
    /// <summary>Reads resource use, or null when the process has ended.</summary>
    /// <param name="processId">The process.</param>
    /// <returns>The sample.</returns>
    public static ResourceSample? Sample(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                return null;
            }

            return new ResourceSample(process.Threads.Count, process.HandleCount, process.WorkingSet64 / 1048576.0, process.PrivateMemorySize64 / 1048576.0);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes every managed thread's stack of a .NET program (Framework or Core). A program that is not .NET, or whose
    /// bitness differs from this process, gets a line saying why instead.
    /// </summary>
    /// <param name="processId">The process.</param>
    /// <param name="maxFrames">Frames shown per thread.</param>
    /// <returns>The stacks as text.</returns>
    public static string ManagedStacks(int processId, int maxFrames = 80)
    {
        var text = new StringBuilder();
        text.AppendLine($"process {processId}, {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}");
        try
        {
            using var target = DataTarget.AttachToProcess(processId, suspend: true);
            if (target.ClrVersions.Length == 0)
            {
                text.AppendLine("No .NET runtime in this process.");
                return text.ToString();
            }

            using var runtime = target.ClrVersions[0].CreateRuntime();
            text.AppendLine($"runtime {target.ClrVersions[0].Version}");
            foreach (var thread in runtime.Threads.Where(t => t.IsAlive))
            {
                var frames = thread.EnumerateStackTrace().Select(f => f.ToString()).Where(f => !string.IsNullOrEmpty(f)).Take(maxFrames).ToList();
                text.AppendLine();
                text.AppendLine($"--- managed thread {thread.ManagedThreadId} (os {thread.OSThreadId}){(thread.CurrentException is { } ex ? " exception " + ex.Type?.Name : string.Empty)}");
                foreach (var frame in frames)
                {
                    text.AppendLine("  " + frame);
                }
            }
        }
        catch (Exception ex) when (ex is ClrDiagnosticsException or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            text.AppendLine($"Stacks not available: {ex.Message}");
        }

        return text.ToString();
    }

    /// <summary>The visible top-level windows of a process.</summary>
    /// <param name="processId">The process.</param>
    /// <returns>The windows.</returns>
    public static IReadOnlyList<IntPtr> WindowsOf(int processId) => NativeMethods.TopWindows(processId);

    /// <summary>True when a window has stopped answering, so drawing it could wait a long time.</summary>
    /// <param name="window">The window.</param>
    /// <returns>True when hung.</returns>
    public static bool IsHung(IntPtr window) => NativeMethods.IsHungAppWindow(window);

    /// <summary>Saves a picture of each window as PNG, even when other windows cover it.</summary>
    /// <param name="windows">The windows.</param>
    /// <param name="folder">Where to write.</param>
    /// <param name="prefix">Start of each file name.</param>
    /// <param name="skipHung">Leaves out windows that do not answer, for callers that must not wait.</param>
    /// <returns>The files written.</returns>
    public static IReadOnlyList<string> SaveScreenshots(IEnumerable<IntPtr> windows, string folder, string prefix, bool skipHung = false)
    {
        ArgumentNullException.ThrowIfNull(windows);
        Directory.CreateDirectory(folder);
        var files = new List<string>();
        var index = 0;
        foreach (var window in windows)
        {
            index++;
            if ((skipHung && IsHung(window)) || Capture(window) is not { } picture)
            {
                continue;
            }

            var path = Path.Combine(folder, $"{prefix}-{index}.png");
            WritePng(path, picture.Width, picture.Height, picture.Bgra);
            files.Add(path);
        }

        return files;
    }

    /// <summary>Writes 32-bit BGRA pixels, top row first, as a PNG file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="bgra">The pixels.</param>
    public static void WritePng(string path, int width, int height, byte[] bgra)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        using var file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)width);
        WriteBigEndian(header, 4, (uint)height);
        header[8] = 8; // bits per channel
        header[9] = 2; // truecolor RGB
        WriteChunk(file, "IHDR", header);

        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[1 + (width * 3)];
            for (var y = 0; y < height; y++)
            {
                row[0] = 0; // no filter
                for (var x = 0; x < width; x++)
                {
                    var source = ((y * width) + x) * 4;
                    row[1 + (x * 3)] = bgra[source + 2];
                    row[2 + (x * 3)] = bgra[source + 1];
                    row[3 + (x * 3)] = bgra[source];
                }

                zlib.Write(row);
            }
        }

        WriteChunk(file, "IDAT", raw.ToArray());
        WriteChunk(file, "IEND", []);
    }

    private static (int Width, int Height, byte[] Bgra)? Capture(IntPtr window)
    {
        if (!NativeMethods.GetWindowRect(window, out var rect))
        {
            return null;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
        {
            return null;
        }

        var screen = NativeMethods.GetDC(IntPtr.Zero);
        var memory = NativeMethods.CreateCompatibleDC(screen);
        var bitmap = NativeMethods.CreateCompatibleBitmap(screen, width, height);
        var previous = NativeMethods.SelectObject(memory, bitmap);
        try
        {
            NativeMethods.PrintWindow(window, memory, NativeMethods.PwRenderFullContent);
            NativeMethods.SelectObject(memory, previous);
            var info = new NativeMethods.BitmapInfoHeader
            {
                Size = 40,
                Width = width,
                Height = -height, // top row first
                Planes = 1,
                BitCount = 32,
            };
            var pixels = new byte[width * height * 4];
            return NativeMethods.GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) == 0 ? null : (width, height, pixels);
        }
        finally
        {
            NativeMethods.DeleteObject(bitmap);
            NativeMethods.DeleteDC(memory);
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static void WriteBigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc32([.. typeBytes, .. data]));
        stream.Write(crc);
    }

    private static readonly Lazy<uint[]> CrcTable = new(() =>
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    });

    private static uint Crc32(byte[] data)
    {
        var table = CrcTable.Value;
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
