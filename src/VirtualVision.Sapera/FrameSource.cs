using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DALSA.SaperaLT.SapClassBasic.VirtualVision
{
    /// <summary>
    /// Where frames come from: the image files of the folder named in sapera.vv.ini next to this DLL (or VV_SAPERA_FRAMES),
    /// subfolders included, in name order with numbers compared as numbers. Each trigger delivers the next image to every
    /// transfer that is grabbing, as an RGB8888 (BGRX) frame.
    ///
    /// Triggers:
    /// - VirtualVision: with endpoint=host:port the DLL connects to a VirtualVision text device there. Each "TRIGGER" line
    ///   delivers the next image ("TRIGGER 5" the fifth, "TRIGGER NG\3.bmp" that file) and is answered
    ///   "FRAME index/count file", or "NOFRAME reason" when no transfer is grabbing.
    /// - The program's own software trigger: softwareTrigger=next (default) delivers the next image, repeat the current one
    ///   again (the first one before any), ignore nothing.
    /// - autoTriggerMs: a trigger every so many milliseconds while a transfer is grabbing, without VirtualVision.
    ///
    /// Every delivered frame is written to sapera.vv.log, which tells which picture each inspection saw.
    /// </summary>
    public sealed class FrameSource
    {
        private static readonly Lazy<FrameSource> Shared = new Lazy<FrameSource>(() => new FrameSource(DllFolder(), true));
        private static readonly string[] DefaultPatterns = { "*.bmp", "*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff" };
        private const string FromVirtualVision = "VirtualVision";
        private readonly object _gate = new object();
        private readonly string _folder;
        private readonly Dictionary<string, string> _settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _images = new List<string>();
        private readonly List<SapTransfer> _transfers = new List<SapTransfer>();
        private readonly BlockingCollection<Request> _requests = new BlockingCollection<Request>();
        private readonly string _logPath;
        private int _next;
        private int _current = -1;
        private int _cachedIndex = -1;
        private byte[] _cached;
        private int _cachedWidth;
        private int _cachedHeight;
        private TextWriter _reply;
        private Timer _autoTrigger;

        /// <summary>Creates a source reading the settings in a folder; for tests, without starting the trigger threads.</summary>
        /// <param name="folder">The folder of sapera.vv.ini and sapera.vv.log.</param>
        /// <param name="start">True to start delivering, connecting and timing triggers.</param>
        public FrameSource(string folder, bool start)
        {
            _folder = folder;
            _logPath = Path.Combine(folder, "sapera.vv.log");
            var ini = Path.Combine(folder, "sapera.vv.ini");
            if (File.Exists(ini))
            {
                foreach (var line in File.ReadAllLines(ini))
                {
                    var text = line.Trim();
                    var equals = text.IndexOf('=');
                    if (equals > 0 && !text.StartsWith(";", StringComparison.Ordinal) && !text.StartsWith("#", StringComparison.Ordinal))
                    {
                        _settings[text.Substring(0, equals).Trim()] = text.Substring(equals + 1).Trim();
                    }
                }
            }

            var frames = Environment.GetEnvironmentVariable("VV_SAPERA_FRAMES");
            if (!string.IsNullOrEmpty(frames))
            {
                _settings["frames"] = frames;
            }

            var root = Setting("frames", string.Empty);
            if (Directory.Exists(root))
            {
                var patterns = Setting("pattern", string.Empty).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToArray();
                var option = Setting("recursive", "true").Equals("false", StringComparison.OrdinalIgnoreCase) ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
                _images.AddRange((patterns.Length > 0 ? patterns : DefaultPatterns)
                    .SelectMany(p => Directory.GetFiles(root, p, option))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(f => Relative(root, f))
                    .OrderBy(f => f, NaturalComparer.Instance)
                    .Select(f => Path.Combine(root, f)));
            }

            Root = root;
            Log($"start: {_images.Count} images from {(root.Length == 0 ? "(no frames setting)" : root)}, endpoint {Setting("endpoint", "-")}, softwareTrigger {SoftwareMode}, autoTriggerMs {AutoTriggerMs}");
            if (start)
            {
                new Thread(Deliverer) { IsBackground = true, Name = "VirtualVision Sapera frames" }.Start();
                if (TryEndpoint(out var host, out var port))
                {
                    new Thread(() => Listen(host, port)) { IsBackground = true, Name = "VirtualVision Sapera trigger" }.Start();
                }

                if (AutoTriggerMs > 0)
                {
                    _autoTrigger = new Timer(_ => Enqueue(new Request(Kind.Next, null, "auto")), null, AutoTriggerMs, AutoTriggerMs);
                }
            }
        }

        private enum Kind
        {
            Next,
            Repeat,
            Pick,
        }

        /// <summary>The one source of this process, for the folder of this DLL.</summary>
        public static FrameSource Instance => Shared.Value;

        /// <summary>The image folder.</summary>
        public string Root { get; }

        /// <summary>The images, in delivery order.</summary>
        public IReadOnlyList<string> Images => _images;

        /// <summary>What the program's software trigger does: next, repeat or ignore.</summary>
        public string SoftwareMode => Setting("softwareTrigger", "next").ToLowerInvariant();

        /// <summary>Milliseconds between automatic triggers, or 0.</summary>
        public int AutoTriggerMs => (int)Number("autoTriggerMs", 0);

        /// <summary>True when automatic triggers are running.</summary>
        public bool AutoTriggering => _autoTrigger != null;

        /// <summary>True to start again from the first image after the last; false to answer NOFRAME.</summary>
        public bool Loop => !Setting("loop", "true").Equals("false", StringComparison.OrdinalIgnoreCase);

        /// <summary>Called by the program's software trigger.</summary>
        public void SoftwareTrigger()
        {
            switch (SoftwareMode)
            {
                case "ignore":
                    Log("software trigger ignored");
                    break;
                case "repeat":
                    Enqueue(new Request(Kind.Repeat, null, "software"));
                    break;
                default:
                    Enqueue(new Request(Kind.Next, null, "software"));
                    break;
            }
        }

        /// <summary>A transfer started grabbing.</summary>
        internal void Attach(SapTransfer transfer)
        {
            lock (_gate)
            {
                if (!_transfers.Contains(transfer))
                {
                    _transfers.Add(transfer);
                    Log("grab started");
                }
            }
        }

        /// <summary>A transfer stopped grabbing.</summary>
        internal void Detach(SapTransfer transfer)
        {
            lock (_gate)
            {
                if (_transfers.Remove(transfer))
                {
                    Log("grab stopped");
                }
            }
        }

        /// <summary>Picks the image a trigger delivers, and moves the sequence on.</summary>
        /// <param name="command">The trigger: empty for the next image, a number (from 1) or a file under the folder.</param>
        /// <param name="repeat">True for the current image again.</param>
        /// <returns>The image's index, or -1 when there is none.</returns>
        public int Choose(string command, bool repeat)
        {
            lock (_gate)
            {
                if (_images.Count == 0)
                {
                    return -1;
                }

                if (repeat)
                {
                    return _current >= 0 ? _current : 0;
                }

                int index;
                if (string.IsNullOrWhiteSpace(command))
                {
                    if (_next >= _images.Count)
                    {
                        if (!Loop)
                        {
                            return -1;
                        }

                        _next = 0;
                        Log("all images delivered; starting again from the first");
                    }

                    index = _next;
                }
                else if (int.TryParse(command, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    index = number - 1;
                }
                else
                {
                    var wanted = command.Replace('/', '\\');
                    index = _images.FindIndex(f => Relative(Root, f).Equals(wanted, StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(f).Equals(wanted, StringComparison.OrdinalIgnoreCase));
                }

                if (index < 0 || index >= _images.Count)
                {
                    return -1;
                }

                _current = index;
                _next = index + 1;
                return index;
            }
        }

        /// <summary>The image file's name under the folder, such as NG\3.bmp.</summary>
        public string NameOf(int index) => Relative(Root, _images[index]);

        /// <summary>Loads an image as BGRX bytes, 4 per pixel, rows without padding.</summary>
        public static byte[] LoadBgrx(string path, out int width, out int height)
        {
            using (var source = new Bitmap(path))
            using (var image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(image))
                {
                    g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
                }

                width = image.Width;
                height = image.Height;
                var bytes = new byte[width * height * 4];
                var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * width * 4, width * 4);
                    }
                }
                finally
                {
                    image.UnlockBits(data);
                }

                return bytes;
            }
        }

        /// <summary>Writes a line to sapera.vv.log.</summary>
        public void Log(string message)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine;
            lock (_logPath)
            {
                try
                {
                    File.AppendAllText(_logPath, line, Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A log that cannot be written must not stop the program's acquisition.
                }
            }
        }

        private static string DllFolder() => Path.GetDirectoryName(typeof(FrameSource).Assembly.Location) ?? ".";

        private static string Relative(string root, string file)
        {
            var prefix = root.TrimEnd('\\', '/') + "\\";
            return file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? file.Substring(prefix.Length) : Path.GetFileName(file);
        }

        private string Setting(string key, string fallback) => _settings.TryGetValue(key, out var value) && value.Length > 0 ? value : fallback;

        private double Number(string key, double fallback) =>
            double.TryParse(Setting(key, string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

        private bool TryEndpoint(out string host, out int port)
        {
            host = null;
            port = 0;
            var endpoint = Setting("endpoint", string.Empty);
            var colon = endpoint.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(endpoint.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port))
            {
                return false;
            }

            host = endpoint.Substring(0, colon);
            return true;
        }

        private void Enqueue(Request request) => _requests.Add(request);

        private void Deliverer()
        {
            foreach (var request in _requests.GetConsumingEnumerable())
            {
                // Only VirtualVision's own triggers are answered, so each TRIGGER it sends gets exactly one reply.
                var answer = request.From == FromVirtualVision;
                try
                {
                    var result = Deliver(request);
                    if (answer)
                    {
                        Reply(result);
                    }
                }
                catch (Exception ex)
                {
                    Log($"trigger ({request.From}) failed: {ex.GetType().Name}: {ex.Message}");
                    if (answer)
                    {
                        Reply("NOFRAME " + ex.GetType().Name);
                    }
                }
            }
        }

        private string Deliver(Request request)
        {
            SapTransfer[] grabbing;
            lock (_gate)
            {
                grabbing = _transfers.Where(t => t.Grabbing).ToArray();
            }

            if (grabbing.Length == 0)
            {
                Log($"trigger ({request.From}) ignored: no transfer is grabbing");
                return "NOFRAME not grabbing";
            }

            var index = Choose(request.Command, request.Kind == Kind.Repeat);
            if (index < 0)
            {
                Log($"trigger ({request.From}) {request.Command}: no image");
                return "NOFRAME no image";
            }

            if (index != _cachedIndex)
            {
                _cached = LoadBgrx(_images[index], out _cachedWidth, out _cachedHeight);
                _cachedIndex = index;
            }

            Log($"frame {index + 1}/{_images.Count} {NameOf(index)} {_cachedWidth}x{_cachedHeight} (trigger: {request.From})");
            foreach (var transfer in grabbing)
            {
                try
                {
                    transfer.Deliver(_cached, _cachedWidth, _cachedHeight);
                }
                catch (Exception ex)
                {
                    // Sapera calls the program from its own thread too; an exception there must not end acquisition.
                    Log($"program's frame handler threw {ex.GetType().Name}: {ex.Message}");
                }
            }

            return $"FRAME {index + 1}/{_images.Count} {NameOf(index)}";
        }

        private void Reply(string text)
        {
            var reply = _reply;
            if (reply == null)
            {
                return;
            }

            try
            {
                reply.WriteLine(text);
                reply.Flush();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is SocketException)
            {
                // The VirtualVision side went away; it reconnects.
            }
        }

        private void Listen(string host, int port)
        {
            var announced = false;
            while (true)
            {
                try
                {
                    using (var client = new TcpClient())
                    {
                        client.Connect(host, port);
                        client.NoDelay = true;
                        Log($"connected to VirtualVision at {host}:{port}");
                        announced = false;
                        var stream = client.GetStream();
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n" })
                        {
                            _reply = writer;
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                var text = line.Trim();
                                if (text.StartsWith("TRIGGER", StringComparison.OrdinalIgnoreCase))
                                {
                                    var argument = text.Substring("TRIGGER".Length).Trim();
                                    Enqueue(new Request(argument.Length == 0 ? Kind.Next : Kind.Pick, argument, FromVirtualVision));
                                }
                            }

                            _reply = null;
                        }

                        Log("VirtualVision closed the trigger connection");
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException)
                {
                    _reply = null;
                    if (!announced)
                    {
                        Log($"waiting for VirtualVision at {host}:{port} ({ex.Message})");
                        announced = true;
                    }
                }

                Thread.Sleep(1000);
            }
        }

        private sealed class Request
        {
            public Request(Kind kind, string command, string from)
            {
                Kind = kind;
                Command = command;
                From = from;
            }

            public Kind Kind { get; }

            public string Command { get; }

            public string From { get; }
        }

        /// <summary>Orders names with numbers compared as numbers: 2.bmp before 10.bmp, "OK (2)" before "OK (10)".</summary>
        public sealed class NaturalComparer : IComparer<string>
        {
            public static readonly NaturalComparer Instance = new NaturalComparer();

            public int Compare(string x, string y)
            {
                if (ReferenceEquals(x, y))
                {
                    return 0;
                }

                if (x == null || y == null)
                {
                    return x == null ? -1 : 1;
                }

                int i = 0, j = 0;
                while (i < x.Length && j < y.Length)
                {
                    if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                    {
                        int si = i, sj = j;
                        while (i < x.Length && char.IsDigit(x[i]))
                        {
                            i++;
                        }

                        while (j < y.Length && char.IsDigit(y[j]))
                        {
                            j++;
                        }

                        var a = x.Substring(si, i - si).TrimStart('0');
                        var b = y.Substring(sj, j - sj).TrimStart('0');
                        var c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                        if (c != 0)
                        {
                            return c;
                        }
                    }
                    else
                    {
                        var c = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                        if (c != 0)
                        {
                            return c;
                        }

                        i++;
                        j++;
                    }
                }

                return (x.Length - i).CompareTo(y.Length - j);
            }
        }
    }
}
