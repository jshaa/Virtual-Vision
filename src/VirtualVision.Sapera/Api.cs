using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DALSA.SaperaLT.SapClassBasic.VirtualVision;

// The Sapera LT .NET classes a program needs to acquire images, with the names and signatures of
// DALSA.SaperaLT.SapClassBasic 8.60. Acquisition comes from FrameSource: image files, delivered on each trigger.
// Members a program calls that are not here make it fail when it first reaches them, with a MissingMethodException.
namespace DALSA.SaperaLT.SapClassBasic
{
    public delegate void SapXferNotifyHandler(object sender, SapXferNotifyEventArgs args);

    public delegate void SapProcessingDoneHandler(object sender, SapProcessingDoneEventArgs args);

    public class SapXferNotifyEventArgs : EventArgs
    {
        internal SapXferNotifyEventArgs(object context, bool trash, int eventCount)
        {
            Context = context;
            Trash = trash;
            EventCount = eventCount;
        }

        public object Context { get; }

        public bool Trash { get; }

        public int EventCount { get; }

        public SapXferPair.XferEventType EventType => SapXferPair.XferEventType.EndOfFrame;
    }

    public class SapProcessingDoneEventArgs : EventArgs
    {
        internal SapProcessingDoneEventArgs(object context)
        {
            Context = context;
        }

        public object Context { get; }
    }

    public enum SapFormat
    {
        Unknown = 0,
        Mono8 = 16844800,
        Mono16 = 16912384,
        RGB888 = 1627920384,
        RGBR888 = 1629427712,
        RGB8888 = 1627987968,
        RGB101010 = 1628053504,
        RGB161616 = 1628123136,
    }

    public class SapLocation
    {
        public SapLocation(string serverName, int resourceIndex)
        {
            ServerName = serverName;
            ResourceIndex = resourceIndex;
        }

        public SapLocation(string serverName)
            : this(serverName, 0)
        {
        }

        public string ServerName { get; }

        public int ResourceIndex { get; }

        public override string ToString() => ServerName + " #" + ResourceIndex;
    }

    public class SapPerformance
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();

        public void Reset() => _watch.Restart();

        public float TimeMicro => (float)(_watch.Elapsed.TotalMilliseconds * 1000);

        public float TimeMilli => (float)_watch.Elapsed.TotalMilliseconds;
    }

    public abstract class SapManager
    {
        public bool Initialized { get; protected set; }

        public void Dispose()
        {
            OnDispose();
            Initialized = false;
            GC.SuppressFinalize(this);
        }

        protected virtual void OnDispose()
        {
        }
    }

    public abstract class SapXferNode : SapManager
    {
        protected SapXferNode(SapLocation location)
        {
            Location = location;
        }

        public SapLocation Location { get; }

        public abstract bool Create();

        public abstract bool Destroy();
    }

    public abstract class SapData
    {
    }

    public class SapDataFRGB : SapData
    {
        public SapDataFRGB(float red, float green, float blue)
        {
            Red = red;
            Green = green;
            Blue = blue;
        }

        public float Red { get; set; }

        public float Green { get; set; }

        public float Blue { get; set; }
    }

    /// <summary>A buffer that holds the latest frame in unmanaged memory, as Sapera buffers do.</summary>
    public class SapBuffer : SapXferNode
    {
        private IntPtr _data;
        private int _size;

        public SapBuffer(int count, SapXferNode srcNode, MemoryType type)
            : base(srcNode?.Location)
        {
            Count = Math.Max(1, count);
            Source = srcNode;
            Type = type;
        }

        public SapBuffer(int count, int width, int height, SapFormat format, MemoryType type)
            : base(null)
        {
            Count = Math.Max(1, count);
            Width = width;
            Height = height;
            Format = format;
            BytesPerPixel = BytesFor(format);
            Type = type;
        }

        public enum MemoryType
        {
            Default = 0,
            Contiguous = 1,
            ScatterGather = 2,
            ScatterGatherPhysical = 4,
            OffScreen = 8,
            OffScreenVideo = 16,
            Overlay = 32,
            Virtual = 64,
        }

        public int Count { get; }

        public int Index { get; set; }

        public int Width { get; private set; }

        public int Height { get; private set; }

        public int BytesPerPixel { get; private set; } = 4;

        public int PixelDepth => BytesPerPixel * 8;

        public int Pitch => Width * BytesPerPixel;

        public SapFormat Format { get; private set; } = SapFormat.RGB8888;

        public MemoryType Type { get; }

        internal SapXferNode Source { get; }

        internal List<SapColorConversion> Conversions { get; } = new List<SapColorConversion>();

        public static bool IsBufferTypeSupported(SapLocation location, MemoryType type) => true;

        public override bool Create()
        {
            Initialized = true;
            return true;
        }

        public override bool Destroy()
        {
            Free();
            Initialized = false;
            return true;
        }

        public bool Clear()
        {
            if (_data != IntPtr.Zero)
            {
                ZeroMemory(_data, _size);
            }

            return true;
        }

        public bool Clear(int index) => Clear();

        public bool GetAddress(out IntPtr address)
        {
            address = _data;
            return _data != IntPtr.Zero;
        }

        public bool GetAddress(int index, out IntPtr address) => GetAddress(out address);

        /// <summary>Copies a frame in: BGRX, 4 bytes per pixel, rows without padding.</summary>
        internal void SetFrame(byte[] bgrx, int width, int height)
        {
            var size = bgrx.Length;
            if (size != _size)
            {
                Free();
                _data = Marshal.AllocHGlobal(size);
                _size = size;
            }

            Marshal.Copy(bgrx, 0, _data, size);
            Width = width;
            Height = height;
            BytesPerPixel = 4;
            Format = SapFormat.RGB8888;
            Index = 0;
        }

        protected override void OnDispose() => Free();

        private static int BytesFor(SapFormat format) => format switch
        {
            SapFormat.Mono8 => 1,
            SapFormat.Mono16 => 2,
            SapFormat.RGB888 => 3,
            SapFormat.RGBR888 => 3,
            SapFormat.RGB161616 => 6,
            _ => 4,
        };

        private static void ZeroMemory(IntPtr data, int size)
        {
            var zeros = new byte[Math.Min(size, 1 << 20)];
            for (var offset = 0; offset < size; offset += zeros.Length)
            {
                Marshal.Copy(zeros, 0, data + offset, Math.Min(zeros.Length, size - offset));
            }
        }

        private void Free()
        {
            if (_data != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_data);
                _data = IntPtr.Zero;
                _size = 0;
            }
        }
    }

    public class SapBufferWithTrash : SapBuffer
    {
        public SapBufferWithTrash(int count, SapXferNode srcNode, MemoryType type)
            : base(count, srcNode, type)
        {
        }

        public SapBufferWithTrash(int count, SapXferNode srcNode)
            : base(count, srcNode, MemoryType.Default)
        {
        }
    }

    public class SapBufferRoi : SapBuffer
    {
        public SapBufferRoi(SapBuffer parent)
            : base(1, parent, MemoryType.Default)
        {
            Parent = parent;
        }

        public SapBuffer Parent { get; }
    }

    public class SapAcquisition : SapXferNode
    {
        public SapAcquisition(SapLocation location, string configFile)
            : base(location)
        {
            ConfigFile = configFile;
        }

        public SapAcquisition(SapLocation location)
            : this(location, null)
        {
        }

        public enum SoftwareTriggerType
        {
            ExternalFrame = 0,
            ExternalLine = 1,
            ExternalShaft = 2,
            External = 3,
        }

        public string ConfigFile { get; }

        public override bool Create()
        {
            FrameSource.Instance.Log($"acquisition {Location} created, config {ConfigFile ?? "-"}");
            Initialized = true;
            return true;
        }

        public override bool Destroy()
        {
            Initialized = false;
            return true;
        }

        public bool SoftwareTrigger(SoftwareTriggerType type)
        {
            FrameSource.Instance.SoftwareTrigger();
            return true;
        }
    }

    public class SapAcqDevice : SapXferNode
    {
        private readonly Dictionary<string, object> _features = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public SapAcqDevice(SapLocation location, bool readOnly)
            : base(location)
        {
            ReadOnly = readOnly;
        }

        public SapAcqDevice(SapLocation location)
            : this(location, false)
        {
        }

        public SapAcqDevice(SapLocation location, string configFile)
            : this(location, false)
        {
        }

        public bool ReadOnly { get; }

        public override bool Create()
        {
            FrameSource.Instance.Log($"device {Location} created");
            Initialized = true;
            return true;
        }

        public override bool Destroy()
        {
            Initialized = false;
            return true;
        }

        public bool SetFeatureValue(string featureName, double featureValue) => Store(featureName, featureValue);

        public bool SetFeatureValue(string featureName, int featureValue) => Store(featureName, featureValue);

        public bool SetFeatureValue(string featureName, long featureValue) => Store(featureName, featureValue);

        public bool SetFeatureValue(string featureName, bool featureValue) => Store(featureName, featureValue);

        public bool SetFeatureValue(string featureName, string featureValue) => Store(featureName, featureValue);

        public bool GetFeatureValue(string featureName, out double featureValue)
        {
            featureValue = _features.TryGetValue(featureName, out var value) ? Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            return true;
        }

        public bool GetFeatureValue(string featureName, out int featureValue)
        {
            featureValue = _features.TryGetValue(featureName, out var value) ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            return true;
        }

        public bool GetFeatureValue(string featureName, out string featureValue)
        {
            featureValue = _features.TryGetValue(featureName, out var value) ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
            return true;
        }

        private bool Store(string name, object value)
        {
            _features[name] = value;
            FrameSource.Instance.Log($"feature {name} = {value}");
            return true;
        }
    }

    public class SapXferPair
    {
        internal SapXferPair(SapXferNode source, SapXferNode destination)
        {
            Source = source;
            Destination = destination;
        }

        public enum XferEventType
        {
            None = 0,
            EndOfFrame = 0x00010000,
            StartOfFrame = 0x00020000,
            EndOfTransfer = 0x00040000,
        }

        public enum CycleMode
        {
            Asynchronous = 0,
            SynchronousWithTrash = 1,
            SynchronousNextEmptyWithTrash = 2,
            NextEmpty = 3,
            WithTrash = 4,
            Synchronous = 5,
            NextWithTrash = 6,
            Off = 7,
        }

        public SapXferNode Source { get; }

        public SapXferNode Destination { get; }

        public XferEventType EventType { get; set; } = XferEventType.EndOfFrame;

        public CycleMode Cycle { get; set; } = CycleMode.WithTrash;
    }

    public class SapTransfer : SapManager
    {
        private int _frames;

        protected SapTransfer(SapXferNode source, SapBuffer destination)
        {
            Destination = destination;
            Pairs = new[] { new SapXferPair(source, destination) };
        }

        public event SapXferNotifyHandler XferNotify;

        public object XferNotifyContext { get; set; }

        public SapXferPair[] Pairs { get; }

        public bool AutoEmpty { get; set; } = true;

        public bool Grabbing { get; private set; }

        internal SapBuffer Destination { get; }

        public bool Create()
        {
            Initialized = true;
            return true;
        }

        public bool Destroy()
        {
            Stop();
            Initialized = false;
            return true;
        }

        public bool Grab()
        {
            Grabbing = true;
            FrameSource.Instance.Attach(this);
            return true;
        }

        public bool Snap()
        {
            Grab();
            FrameSource.Instance.SoftwareTrigger();
            return true;
        }

        public bool Snap(int count) => Snap();

        public bool Freeze()
        {
            Stop();
            return true;
        }

        public bool Abort()
        {
            Stop();
            return true;
        }

        public bool Wait(int timeout) => true;

        /// <summary>Puts a frame (BGRX) in the destination and its color conversions, then notifies the program.</summary>
        internal void Deliver(byte[] bgrx, int width, int height)
        {
            Destination.SetFrame(bgrx, width, height);
            foreach (var conversion in Destination.Conversions)
            {
                conversion.OutputBuffer.SetFrame(bgrx, width, height);
            }

            var handler = XferNotify;
            if (handler != null && Pairs[0].EventType != SapXferPair.XferEventType.None)
            {
                handler(this, new SapXferNotifyEventArgs(XferNotifyContext, trash: false, eventCount: ++_frames));
            }
        }

        protected override void OnDispose() => Stop();

        private void Stop()
        {
            Grabbing = false;
            FrameSource.Instance.Detach(this);
        }
    }

    public class SapAcqToBuf : SapTransfer
    {
        public SapAcqToBuf(SapAcquisition source, SapBuffer destination)
            : base(source, destination)
        {
        }
    }

    public class SapAcqDeviceToBuf : SapTransfer
    {
        public SapAcqDeviceToBuf(SapAcqDevice source, SapBuffer destination)
            : base(source, destination)
        {
        }
    }

    public abstract class SapProcessing : SapManager
    {
        protected SapProcessing(SapBuffer pBuffers)
        {
            Buffer = pBuffers;
        }

        public event SapProcessingDoneHandler ProcessingDone;

        public SapBuffer Buffer { get; }

        public int Index { get; set; }

        public bool AutoEmpty { get; set; }

        public bool ProcessingDoneEnable { get; set; }

        public object ProcessingDoneContext { get; set; }

        public abstract bool Run();

        public bool Create()
        {
            Initialized = true;
            return true;
        }

        public bool Destroy()
        {
            Initialized = false;
            return true;
        }

        public void Execute() => ExecuteNext();

        public void Execute(int index) => ExecuteNext();

        /// <summary>Runs the program's processing on the latest frame, then reports it done.</summary>
        public void ExecuteNext()
        {
            Index = Buffer?.Index ?? 0;
            Run();
            if (ProcessingDoneEnable)
            {
                ProcessingDone?.Invoke(this, new SapProcessingDoneEventArgs(ProcessingDoneContext));
            }
        }
    }

    public class SapColorConversion : SapManager
    {
        public SapColorConversion(SapAcquisition acquisition, SapBuffer buffer)
        {
            Acquisition = acquisition;
            InputBuffer = buffer;
            OutputBuffer = new SapBuffer(1, buffer, SapBuffer.MemoryType.Default);
            buffer?.Conversions.Add(this);
        }

        public SapColorConversion(SapBuffer buffer)
            : this(null, buffer)
        {
        }

        public enum ColorAlign
        {
            GBRG = 0,
            BGGR = 1,
            RGGB = 2,
            GRBG = 3,
            RGBG = 4,
            BGRG = 5,
        }

        public enum ColorMethod
        {
            Method1 = 1,
            Method2 = 2,
            Method3 = 3,
            Method4 = 4,
            Method5 = 5,
            Method6 = 6,
            Method7 = 7,
        }

        public SapAcquisition Acquisition { get; }

        public SapBuffer InputBuffer { get; }

        public SapBuffer OutputBuffer { get; }

        public SapFormat OutputFormat { get; set; } = SapFormat.RGB8888;

        public bool SoftwareEnabled { get; private set; }

        public bool HardwareEnabled => false;

        public bool Enabled => SoftwareEnabled;

        public ColorAlign Align { get; set; } = ColorAlign.RGGB;

        public ColorMethod Method { get; set; } = ColorMethod.Method1;

        public float Gamma { get; set; } = 1;

        public SapDataFRGB WBGain { get; set; } = new SapDataFRGB(1, 1, 1);

        public bool Create()
        {
            OutputBuffer.Create();
            Initialized = true;
            return true;
        }

        public bool Destroy()
        {
            OutputBuffer.Destroy();
            Initialized = false;
            return true;
        }

        /// <summary>Frames arrive already in color, so enabling only records that conversion is on, in software.</summary>
        public bool Enable(bool enable, bool useHardware)
        {
            SoftwareEnabled = enable;
            return true;
        }

        public bool Convert(int index) => true;

        public bool Convert() => true;

        protected override void OnDispose() => OutputBuffer.Dispose();
    }
}
