using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading;
using Intel.RealSense.VirtualVision;

// The part of the Intel RealSense .NET wrapper's API that programs use to stream color and aligned depth, with the
// wrapper's names, base classes and enum values, so a program built against the wrapper runs against this unchanged.
// Nothing here talks to a camera: frames come from FrameSource.
namespace Intel.RealSense.Base
{
    public class Object : IDisposable
    {
        public virtual void Dispose()
        {
            GC.SuppressFinalize(this);
        }
    }

    public class PooledObject : Object
    {
    }

    public class RefCountedPooledObject : PooledObject
    {
    }
}

namespace Intel.RealSense.Math
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Vertex
    {
        public float x;
        public float y;
        public float z;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TextureCoordinate
    {
        public float u;
        public float v;
    }
}

namespace Intel.RealSense
{
    public enum Stream
    {
        Any = 0,
        Depth = 1,
        Color = 2,
        Infrared = 3,
        Fisheye = 4,
        Gyro = 5,
        Accel = 6,
        Gpio = 7,
        Pose = 8,
        Confidence = 9,
    }

    public enum Format
    {
        Any = 0,
        Z16 = 1,
        Disparity16 = 2,
        Xyz32f = 3,
        Yuyv = 4,
        Rgb8 = 5,
        Bgr8 = 6,
        Rgba8 = 7,
        Bgra8 = 8,
        Y8 = 9,
        Y16 = 10,
    }

    public enum CameraInfo
    {
        Name = 0,
        SerialNumber = 1,
        FirmwareVersion = 2,
        RecommendedFirmwareVersion = 3,
        PhysicalPort = 4,
        DebugOpCode = 5,
        AdvancedMode = 6,
        ProductId = 7,
        CameraLocked = 8,
        UsbTypeDescriptor = 9,
    }

    public enum Distortion
    {
        None = 0,
        ModifiedBrownConrady = 1,
        InverseBrownConrady = 2,
        Ftheta = 3,
        BrownConrady = 4,
        KannalaBrandt4 = 5,
    }

    public enum Option
    {
        BacklightCompensation = 0,
        Brightness = 1,
        Contrast = 2,
        Exposure = 3,
        Gain = 4,
        Gamma = 5,
        Hue = 6,
        Saturation = 7,
        Sharpness = 8,
        WhiteBalance = 9,
        EnableAutoExposure = 10,
        EnableAutoWhiteBalance = 11,
        VisualPreset = 12,
        LaserPower = 13,
        EmitterEnabled = 18,
        PowerLineFrequency = 22,
        DepthUnits = 28,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Intrinsics
    {
        public int width;
        public int height;
        public float ppx;
        public float ppy;
        public float fx;
        public float fy;
        public Distortion model;
        public float[] coeffs;
    }

    public interface IOption
    {
        Option Key { get; }

        float Value { get; set; }
    }

    public interface IOptionsContainer : IEnumerable<IOption>
    {
        IOption this[Option option] { get; }

        bool Supports(Option option);
    }

    public interface IOptions
    {
        IOptionsContainer Options { get; }
    }

    internal sealed class SimpleOption : IOption
    {
        public SimpleOption(Option key, float value)
        {
            Key = key;
            Value = value;
        }

        public Option Key { get; }

        public float Value { get; set; }
    }

    internal sealed class OptionsContainer : IOptionsContainer
    {
        private readonly Dictionary<Option, IOption> _options = new Dictionary<Option, IOption>();

        public IOption this[Option option]
        {
            get
            {
                if (!_options.TryGetValue(option, out var found))
                {
                    found = new SimpleOption(option, option == Option.DepthUnits ? 0.001f : 0f);
                    _options[option] = found;
                }

                return found;
            }
        }

        // A virtual camera accepts every setting; the values are kept so programs read back what they wrote.
        public bool Supports(Option option) => true;

        public IEnumerator<IOption> GetEnumerator() => _options.Values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class InfoCollection : IEnumerable<KeyValuePair<CameraInfo, string>>
    {
        private readonly Dictionary<CameraInfo, string> _info;

        internal InfoCollection(Dictionary<CameraInfo, string> info)
        {
            _info = info;
        }

        public string this[CameraInfo info] => _info.TryGetValue(info, out var value) ? value : string.Empty;

        public bool Supports(CameraInfo info) => _info.ContainsKey(info);

        public IEnumerator<KeyValuePair<CameraInfo, string>> GetEnumerator() => _info.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class Sensor : Base.RefCountedPooledObject, IOptions
    {
        internal Sensor(string name)
        {
            Info = new InfoCollection(new Dictionary<CameraInfo, string> { [CameraInfo.Name] = name, [CameraInfo.SerialNumber] = FrameSource.Instance.Serial });
        }

        public InfoCollection Info { get; }

        public IOptionsContainer Options { get; } = new OptionsContainer();
    }

    public class Device : Base.RefCountedPooledObject
    {
        private readonly ReadOnlyCollection<Sensor> _sensors = new ReadOnlyCollection<Sensor>(new List<Sensor> { new Sensor("Stereo Module"), new Sensor("RGB Camera") });

        internal Device()
        {
            var source = FrameSource.Instance;
            Info = new InfoCollection(new Dictionary<CameraInfo, string>
            {
                [CameraInfo.Name] = source.DeviceName,
                [CameraInfo.SerialNumber] = source.Serial,
                [CameraInfo.FirmwareVersion] = "VirtualVision",
                [CameraInfo.AdvancedMode] = "YES",
                [CameraInfo.ProductId] = "0B3A",
            });
        }

        public InfoCollection Info { get; }

        public ReadOnlyCollection<Sensor> QuerySensors() => _sensors;
    }

    public class AdvancedDevice : Device
    {
        private string _json = "{}";

        internal AdvancedDevice()
        {
        }

        public bool AdvancedModeEnabled { get; set; } = true;

        public string JsonConfiguration
        {
            get => _json;
            set
            {
                _json = value ?? "{}";
                FrameSource.Instance.Log($"advanced settings received ({_json.Length} characters), not applied to image files");
            }
        }

        public static AdvancedDevice FromDevice(Device dev) => new AdvancedDevice();
    }

    public class DeviceList : Base.Object, IEnumerable<Device>
    {
        private readonly List<Device> _devices = new List<Device> { new Device() };

        public int Count => _devices.Count;

        public Device this[int index] => _devices[index];

        public IEnumerator<Device> GetEnumerator() => _devices.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class Context : IDisposable
    {
        public DeviceList QueryDevices(bool include_platform_camera = false) => new DeviceList();

        public void Dispose()
        {
        }
    }

    public class StreamProfile : Base.PooledObject
    {
        internal StreamProfile(Stream stream, Format format, int width, int height)
        {
            Stream = stream;
            Format = format;
            Width = width;
            Height = height;
        }

        public Stream Stream { get; }

        public Format Format { get; }

        internal int Width { get; }

        internal int Height { get; }

        public T As<T>()
            where T : StreamProfile
        {
            if (this is T same)
            {
                return same;
            }

            if (typeof(T) == typeof(VideoStreamProfile))
            {
                return (T)(StreamProfile)new VideoStreamProfile(Stream, Format, Width, Height);
            }

            throw new InvalidCastException($"Cannot treat a {GetType().Name} as {typeof(T).Name}.");
        }
    }

    public class VideoStreamProfile : StreamProfile
    {
        internal VideoStreamProfile(Stream stream, Format format, int width, int height)
            : base(stream, format, width, height)
        {
        }

        public new int Width => base.Width;

        public new int Height => base.Height;

        public Intrinsics GetIntrinsics() => FrameSource.Instance.IntrinsicsFor(Width, Height);
    }

    /// <summary>
    /// Pixels shared by the frame objects handed out for one capture. Programs read them through an address, so they live
    /// in unmanaged memory, freed when the last frame object is disposed or, like the real wrapper's frames, finalized:
    /// a frame a program forgets to dispose must not stay in memory for ever.
    /// </summary>
    internal sealed class FrameMemory
    {
        private readonly int _length;
        private IntPtr _address;
        private int _users;

        public FrameMemory(byte[] bytes)
        {
            Bytes = bytes;
            _length = bytes.Length;
            _address = Marshal.AllocHGlobal(_length);
            Marshal.Copy(bytes, 0, _address, _length);
            GC.AddMemoryPressure(_length);
        }

        ~FrameMemory() => Free();

        public byte[] Bytes { get; }

        public IntPtr Address => _address;

        public void AddUser() => Interlocked.Increment(ref _users);

        public void RemoveUser()
        {
            if (Interlocked.Decrement(ref _users) == 0)
            {
                Free();
                GC.SuppressFinalize(this);
            }
        }

        private void Free()
        {
            var address = Interlocked.Exchange(ref _address, IntPtr.Zero);
            if (address != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(address);
                GC.RemoveMemoryPressure(_length);
            }
        }
    }

    public class Frame : Base.PooledObject
    {
        private FrameMemory _memory;

        internal Frame(FrameMemory memory, StreamProfile profile)
        {
            _memory = memory;
            _memory?.AddUser();
            Profile = profile;
        }

        // The real wrapper releases a frame nobody disposed when the garbage collector finds it; so does this one.
        ~Frame() => Interlocked.Exchange(ref _memory, null)?.RemoveUser();

        public IntPtr Data => _memory?.Address ?? IntPtr.Zero;

        public StreamProfile Profile { get; }

        internal FrameMemory Memory => _memory;

        public T As<T>()
            where T : Frame
        {
            if (this is T)
            {
                return (T)Share();
            }

            throw new InvalidCastException($"Cannot treat a {GetType().Name} as {typeof(T).Name}.");
        }

        public override void Dispose()
        {
            Interlocked.Exchange(ref _memory, null)?.RemoveUser();
            base.Dispose();
        }

        internal virtual Frame Share() => new Frame(_memory, Profile);
    }

    public class VideoFrame : Frame
    {
        internal VideoFrame(FrameMemory memory, StreamProfile profile, int width, int height, int bytesPerPixel)
            : base(memory, profile)
        {
            Width = width;
            Height = height;
            BitsPerPixel = bytesPerPixel * 8;
            Stride = width * bytesPerPixel;
        }

        public int Width { get; }

        public int Height { get; }

        public int Stride { get; }

        public int BitsPerPixel { get; }

        internal override Frame Share() => new VideoFrame(Memory, Profile, Width, Height, BitsPerPixel / 8);
    }

    public class DepthFrame : VideoFrame
    {
        internal DepthFrame(FrameMemory memory, StreamProfile profile, int width, int height)
            : base(memory, profile, width, height, 2)
        {
        }

        public float GetDistance(int x, int y)
        {
            var bytes = Memory?.Bytes;
            if (bytes == null || x < 0 || y < 0 || x >= Width || y >= Height)
            {
                return 0;
            }

            var i = ((y * Width) + x) * 2;
            return (bytes[i] | (bytes[i + 1] << 8)) * 0.001f;
        }

        internal override Frame Share() => new DepthFrame(Memory, Profile, Width, Height);
    }

    public class Points : Frame
    {
        private readonly Math.Vertex[] _vertices;
        private readonly Math.TextureCoordinate[] _coords;

        internal Points(Math.Vertex[] vertices, Math.TextureCoordinate[] coords, StreamProfile profile)
            : base(null, profile)
        {
            _vertices = vertices;
            _coords = coords;
        }

        public int Count => _vertices.Length;

        public void CopyVertices<T>(T[] array)
        {
            if (array is Math.Vertex[] target)
            {
                Array.Copy(_vertices, target, System.Math.Min(target.Length, _vertices.Length));
                return;
            }

            throw new ArgumentException("Vertices copy into Intel.RealSense.Math.Vertex[].", nameof(array));
        }

        public void CopyTextureCoords<T>(T[] textureArray)
        {
            if (textureArray is Math.TextureCoordinate[] target)
            {
                Array.Copy(_coords, target, System.Math.Min(target.Length, _coords.Length));
                return;
            }

            throw new ArgumentException("Texture coordinates copy into Intel.RealSense.Math.TextureCoordinate[].", nameof(textureArray));
        }

        internal override Frame Share() => new Points(_vertices, _coords, Profile);
    }

    public class FrameSet : Frame, IEnumerable<Frame>
    {
        private readonly VideoFrame _color;
        private readonly DepthFrame _depth;

        internal FrameSet(VideoFrame color, DepthFrame depth)
            : base(null, color.Profile)
        {
            _color = color;
            _depth = depth;
        }

        public VideoFrame ColorFrame => (VideoFrame)_color.Share();

        public DepthFrame DepthFrame => (DepthFrame)_depth.Share();

        public int Count => 2;

        public IEnumerator<Frame> GetEnumerator() => new List<Frame> { ColorFrame, DepthFrame }.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override void Dispose()
        {
            _color.Dispose();
            _depth.Dispose();
            base.Dispose();
        }

        internal override Frame Share() => new FrameSet((VideoFrame)_color.Share(), (DepthFrame)_depth.Share());
    }

    public class Config : Base.Object
    {
        internal int ColorWidth { get; private set; } = 1280;

        internal int ColorHeight { get; private set; } = 720;

        internal Format ColorFormat { get; private set; } = Format.Bgr8;

        public void EnableDevice(string serial)
        {
            FrameSource.Instance.Log("device " + serial);
        }

        public void EnableStream(Stream stream_type, int width, int height, Format format = Format.Any, int framerate = 0)
        {
            if (stream_type == Stream.Color)
            {
                ColorWidth = width > 0 ? width : ColorWidth;
                ColorHeight = height > 0 ? height : ColorHeight;
                ColorFormat = format == Format.Any ? Format.Bgr8 : format;
            }

            FrameSource.Instance.Log($"stream {stream_type} {width}x{height} {format} {framerate} fps");
        }
    }

    public class PipelineProfile : Base.Object
    {
    }

    public class Pipeline : Base.Object
    {
        private Config _config = new Config();
        private bool _running;
        private DateTime _last = DateTime.MinValue;

        public PipelineProfile Start(Config cfg)
        {
            _config = cfg ?? new Config();
            _running = true;
            FrameSource.Instance.Restart();
            FrameSource.Instance.Log("pipeline start");
            return new PipelineProfile();
        }

        public PipelineProfile Start() => Start(new Config());

        public void Stop()
        {
            _running = false;
            FrameSource.Instance.Log("pipeline stop");
        }

        public FrameSet WaitForFrames(uint timeout_ms = 5000)
        {
            if (!_running)
            {
                throw new InvalidOperationException("Pipeline is not started.");
            }

            // About 30 frames per second, as the camera streams them.
            var wait = 33 - (int)(DateTime.UtcNow - _last).TotalMilliseconds;
            if (wait > 0)
            {
                Thread.Sleep(wait);
            }

            _last = DateTime.UtcNow;
            int width = _config.ColorWidth, height = _config.ColorHeight;
            FrameSource.Instance.Current(width, height, timeout_ms, out var bgr, out var depth);
            var color = (byte[])bgr.Clone();
            if (_config.ColorFormat == Format.Rgb8)
            {
                for (var i = 0; i < color.Length; i += 3)
                {
                    (color[i], color[i + 2]) = (color[i + 2], color[i]);
                }
            }

            var colorProfile = new VideoStreamProfile(Stream.Color, _config.ColorFormat, width, height);
            var depthProfile = new VideoStreamProfile(Stream.Depth, Format.Z16, width, height);
            return new FrameSet(
                new VideoFrame(new FrameMemory(color), colorProfile, width, height, 3),
                new DepthFrame(new FrameMemory((byte[])depth.Clone()), depthProfile, width, height));
        }

        public bool PollForFrames(out FrameSet result)
        {
            result = WaitForFrames();
            return true;
        }
    }

    public class ProcessingBlock : Base.Object, IOptions
    {
        public IOptionsContainer Options { get; } = new OptionsContainer();

        public virtual Frame Process(Frame original) => original is FrameSet set ? set.Share() : original;
    }

    public class Align : ProcessingBlock
    {
        public Align(Stream align_to)
        {
            AlignTo = align_to;
        }

        public Stream AlignTo { get; }

        // Depth is generated at the color image's size and viewpoint, so it is aligned already.
        public override Frame Process(Frame original) => base.Process(original);
    }

    public class PointCloud : ProcessingBlock
    {
        private VideoFrame _texture;

        public void MapTexture(VideoFrame texture)
        {
            _texture = texture;
        }

        // Deprojects every depth pixel with the color intrinsics (depth is aligned to color).
        public override Frame Process(Frame original)
        {
            var depth = original as DepthFrame ?? (original as FrameSet)?.DepthFrame
                ?? throw new ArgumentException("PointCloud needs a depth frame.", nameof(original));
            var width = depth.Width;
            var height = depth.Height;
            var intrinsics = FrameSource.Instance.IntrinsicsFor(width, height);
            var bytes = depth.Memory.Bytes;
            var vertices = new Math.Vertex[width * height];
            var coords = new Math.TextureCoordinate[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var i = (y * width) + x;
                    var z = (bytes[i * 2] | (bytes[(i * 2) + 1] << 8)) * 0.001f;
                    vertices[i] = new Math.Vertex { x = (x - intrinsics.ppx) / intrinsics.fx * z, y = (y - intrinsics.ppy) / intrinsics.fy * z, z = z };
                    coords[i] = new Math.TextureCoordinate { u = (x + 0.5f) / width, v = (y + 0.5f) / height };
                }
            }

            return new Points(vertices, coords, depth.Profile);
        }
    }
}
