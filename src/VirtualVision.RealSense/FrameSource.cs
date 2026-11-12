using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Intel.RealSense.VirtualVision
{
    /// <summary>
    /// Where the frames come from: the image files named in realsense.vv.ini next to this DLL (or VV_REALSENSE_FRAMES). Each
    /// image is shown for holdMs, then the next; the depth is a flat plane at depthMm, raised by objectHeightMm inside the
    /// polygons of a YOLO segmentation label file with the image's name (.txt), when there is one. With advanceOnTimeoutMs,
    /// the image changes only after a grab made with that timeout instead: programs often grab their inspection frame with
    /// a longer timeout than their live preview, so each inspection then sees the next image. Every image change and
    /// inspection grab is written to realsense.vv.log, which says which picture each inspection saw.
    /// </summary>
    public sealed class FrameSource
    {
        private static readonly Lazy<FrameSource> Shared = new Lazy<FrameSource>(() => new FrameSource());
        private readonly object _gate = new object();
        private readonly string _folder = Path.GetDirectoryName(typeof(FrameSource).Assembly.Location) ?? ".";
        private readonly Dictionary<string, string> _settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _images = new List<string>();
        private int _cachedIndex = -1;
        private byte[] _cachedColor;
        private byte[] _cachedDepth;
        private DateTime _started = DateTime.UtcNow;
        private int _nextIndex;

        private FrameSource()
        {
            var ini = Path.Combine(_folder, "realsense.vv.ini");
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

            var frames = Environment.GetEnvironmentVariable("VV_REALSENSE_FRAMES");
            if (!string.IsNullOrEmpty(frames))
            {
                _settings["frames"] = frames;
            }

            var folder = Setting("frames", string.Empty);
            if (Directory.Exists(folder))
            {
                _images.AddRange(Directory.GetFiles(folder, Setting("pattern", "*.png"))
                    .OrderBy(f => LeadingNumber(Path.GetFileName(f)))
                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase));
            }

            Log($"source {folder}: {_images.Count} images, hold {HoldMs} ms, depth {DepthMm} mm, object height {ObjectHeightMm} mm");
        }

        /// <summary>The one source of this process.</summary>
        public static FrameSource Instance => Shared.Value;

        /// <summary>The device name programs see.</summary>
        public string DeviceName => Setting("deviceName", "Intel RealSense D435I");

        /// <summary>The serial number programs see.</summary>
        public string Serial => Setting("serial", "VV0000000001");

        /// <summary>How long each image is shown.</summary>
        public int HoldMs => (int)Number("holdMs", 3000);

        /// <summary>Distance to the flat background, in millimeters.</summary>
        public double DepthMm => Number("depthMm", 800);

        /// <summary>Height of labeled objects above the background, in millimeters.</summary>
        public double ObjectHeightMm => Number("objectHeightMm", 40);

        /// <summary>Focal length in pixels at 1280 pixels wide; scaled for other widths.</summary>
        public double FocalAt1280 => Number("fx", 910);

        /// <summary>The grab timeout that marks an inspection grab, or 0 to change images by time.</summary>
        public int AdvanceOnTimeoutMs => (int)Number("advanceOnTimeoutMs", 0);

        /// <summary>Number of images.</summary>
        public int Count => _images.Count;

        /// <summary>Starts the image sequence from the first image.</summary>
        public void Restart()
        {
            lock (_gate)
            {
                _started = DateTime.UtcNow;
            }
        }

        /// <summary>Intrinsics of an image of the given size.</summary>
        public Intrinsics IntrinsicsFor(int width, int height)
        {
            var f = (float)(FocalAt1280 * width / 1280.0);
            return new Intrinsics { width = width, height = height, fx = f, fy = f, ppx = width / 2f, ppy = height / 2f, model = Distortion.BrownConrady, coeffs = new float[5] };
        }

        /// <summary>The current picture as BGR bytes and 16-bit depth in millimeters, at the requested size.</summary>
        public void Current(int width, int height, out byte[] bgr, out byte[] depth) => Current(width, height, 0, out bgr, out depth);

        /// <summary>The picture for a grab made with the given timeout.</summary>
        public void Current(int width, int height, uint timeoutMs, out byte[] bgr, out byte[] depth)
        {
            lock (_gate)
            {
                if (_images.Count == 0)
                {
                    bgr = new byte[width * height * 3];
                    depth = Plane(width, height, null);
                    return;
                }

                var byGrab = AdvanceOnTimeoutMs > 0;
                var index = byGrab ? _nextIndex % _images.Count : (int)((DateTime.UtcNow - _started).TotalMilliseconds / System.Math.Max(1, HoldMs)) % _images.Count;
                if (index != _cachedIndex || _cachedColor == null || _cachedColor.Length != width * height * 3)
                {
                    Load(_images[index], width, height);
                    _cachedIndex = index;
                    Log($"image {index + 1}/{_images.Count} {Path.GetFileName(_images[index])}");
                }

                bgr = _cachedColor;
                depth = _cachedDepth;
                if (byGrab && timeoutMs == AdvanceOnTimeoutMs)
                {
                    Log($"inspection grab: image {index + 1}/{_images.Count} {Path.GetFileName(_images[index])}");
                    _nextIndex++;
                }
            }
        }

        /// <summary>Writes a line to realsense.vv.log next to this DLL.</summary>
        public void Log(string text)
        {
            try
            {
                lock (_gate)
                {
                    File.AppendAllText(Path.Combine(_folder, "realsense.vv.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + text + Environment.NewLine);
                }
            }
            catch (IOException)
            {
                // Logging must never stop the program under test.
            }
        }

        private static long LeadingNumber(string name)
        {
            var match = Regex.Match(name, "^\\d+");
            return match.Success ? long.Parse(match.Value, CultureInfo.InvariantCulture) : long.MaxValue;
        }

        private string Setting(string key, string fallback) => _settings.TryGetValue(key, out var value) && value.Length > 0 ? value : fallback;

        private double Number(string key, double fallback) =>
            double.TryParse(Setting(key, string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

        private void Load(string path, int width, int height)
        {
            using (var source = new Bitmap(path))
            using (var scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(scaled))
                {
                    g.DrawImage(source, 0, 0, width, height);
                }

                var rect = new Rectangle(0, 0, width, height);
                var data = scaled.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    // Format24bppRgb is stored blue, green, red: what a Bgr8 stream delivers.
                    _cachedColor = new byte[width * height * 3];
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(data.Scan0 + (y * data.Stride), _cachedColor, y * width * 3, width * 3);
                    }
                }
                finally
                {
                    scaled.UnlockBits(data);
                }
            }

            var labels = Path.ChangeExtension(path, ".txt");
            _cachedDepth = Plane(width, height, File.Exists(labels) && !string.Equals(Setting("labels", "true"), "false", StringComparison.OrdinalIgnoreCase) ? labels : null);
        }

        // A flat plane at depthMm, with the labeled polygons raised by objectHeightMm.
        private byte[] Plane(int width, int height, string labels)
        {
            var background = (ushort)System.Math.Round(DepthMm);
            var top = (ushort)System.Math.Max(1, System.Math.Round(DepthMm - ObjectHeightMm));
            var depth = new byte[width * height * 2];
            for (var i = 0; i < width * height; i++)
            {
                depth[i * 2] = (byte)(background & 0xFF);
                depth[(i * 2) + 1] = (byte)(background >> 8);
            }

            if (labels == null)
            {
                return depth;
            }

            using (var mask = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(mask))
                {
                    g.Clear(Color.Black);
                    foreach (var line in File.ReadAllLines(labels))
                    {
                        var values = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1)
                            .Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                        if (values.Length >= 6)
                        {
                            var points = Enumerable.Range(0, values.Length / 2).Select(p => new PointF(values[p * 2] * width, values[(p * 2) + 1] * height)).ToArray();
                            g.FillPolygon(Brushes.White, points);
                        }
                    }
                }

                var data = mask.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var row = new byte[data.Stride];
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, data.Stride);
                        for (var x = 0; x < width; x++)
                        {
                            if (row[x * 3] != 0)
                            {
                                var i = (y * width) + x;
                                depth[i * 2] = (byte)(top & 0xFF);
                                depth[(i * 2) + 1] = (byte)(top >> 8);
                            }
                        }
                    }
                }
                finally
                {
                    mask.UnlockBits(data);
                }
            }

            return depth;
        }
    }
}
