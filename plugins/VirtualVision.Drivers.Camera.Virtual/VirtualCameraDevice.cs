using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Settings of a virtual camera.</summary>
public sealed class CameraOptions
{
    /// <summary>Simulated exposure time.</summary>
    public double ExposureMs { get; set; } = 10;

    /// <summary>Simulated readout and inspection time.</summary>
    public double ProcessingMs { get; set; } = 80;

    /// <summary>Largest random time added to each frame.</summary>
    public double JitterMs { get; set; }

    /// <summary>Width of generated frames.</summary>
    public int Width { get; set; } = 640;

    /// <summary>Height of generated frames.</summary>
    public int Height { get; set; } = 480;

    /// <summary>Folder of images to deliver in name order, repeating. Generated frames are used when empty.</summary>
    public string? ImageDirectory { get; set; }

    /// <summary>Chance from 0 to 1 that an inspection reports NG.</summary>
    public double NgRate { get; set; }
}

/// <summary>
/// A software-triggered camera with a simulated inspection result. Supported faults: drop-frame (the frame never
/// arrives), frame-delay (Magnitude = ms), wrong-result (the result is inverted) and reject-trigger.
/// </summary>
public sealed class VirtualCameraDevice : VirtualDeviceBase, ICamera, IManualControl
{
    private static readonly string[] ImageExtensions = [".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff"];

    private readonly CameraOptions _options;
    private readonly string[] _imageFiles;
    private ulong _patternSeed;
    private long _frameNumber;
    private long _triggerCount;
    private long _rejectedCount;
    private long _droppedCount;
    private bool _busy;
    private ScheduleHandle _pending;
    private CameraFrame? _lastFrame;

    /// <summary>Creates the camera.</summary>
    /// <param name="id">Unique device id.</param>
    /// <param name="options">Settings.</param>
    public VirtualCameraDevice(string id, CameraOptions options)
        : base(id)
    {
        _options = options;
        if (options.Width <= 0 || options.Height <= 0)
        {
            throw new ArgumentException("Frame size must be positive.", nameof(options));
        }

        _imageFiles = string.IsNullOrWhiteSpace(options.ImageDirectory)
            ? []
            : Directory.GetFiles(options.ImageDirectory)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .ToArray();
        if (!string.IsNullOrWhiteSpace(options.ImageDirectory) && _imageFiles.Length == 0)
        {
            throw new ArgumentException($"No images were found in '{options.ImageDirectory}'.", nameof(options));
        }

        ManualCommands = [new ManualCommand("trigger", "트리거", []), new ManualCommand("reset", "리셋", [])];
    }

    /// <inheritdoc />
    public event Action<CameraFrame>? FrameReady;

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <summary>The most recent frame delivered.</summary>
    public CameraFrame? LastFrame => _lastFrame;

    /// <inheritdoc />
    public override void Initialize(IDeviceContext context)
    {
        base.Initialize(context);
        _patternSeed = context.Random.NextUInt64();
    }

    /// <inheritdoc />
    public bool Trigger()
    {
        if (Health != DeviceHealth.Running)
        {
            Reject("not-running");
            return false;
        }

        if (_busy)
        {
            Reject("busy");
            return false;
        }

        if (Context.Faults.TryFire("reject-trigger", out _))
        {
            Reject("fault");
            return false;
        }

        _busy = true;
        _triggerCount++;
        var triggerTime = Context.Scheduler.Now;
        var delayMs = _options.ExposureMs + _options.ProcessingMs;
        if (_options.JitterMs > 0)
        {
            delayMs += Context.Random.NextDouble() * _options.JitterMs;
        }

        if (Context.Faults.TryFire("frame-delay", out var delayFault))
        {
            delayMs += delayFault!.Magnitude;
        }

        Context.Events.Publish("camera.trigger", _triggerCount.ToString(CultureInfo.InvariantCulture));
        _pending = Context.Scheduler.After(SimDuration.FromMilliseconds(delayMs), () => Deliver(triggerTime));
        return true;
    }

    /// <inheritdoc />
    public override void Stop()
    {
        Context.Scheduler.Cancel(_pending);
        _busy = false;
        base.Stop();
    }

    /// <inheritdoc />
    public override void Reset()
    {
        Context.Scheduler.Cancel(_pending);
        _busy = false;
        Context.Faults.Clear();
        base.Reset();
    }

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        switch (commandId)
        {
            case "trigger":
                return Trigger() ? "트리거됨" : "거부됨";
            case "reset":
                Reset();
                return "리셋됨";
            default:
                throw new ArgumentException($"Unknown command '{commandId}'.", nameof(commandId));
        }
    }

    /// <inheritdoc />
    public override DeviceSnapshot CaptureSnapshot()
    {
        return new DeviceSnapshot(Id, Health,
        [
            new("프레임", _frameNumber.ToString(CultureInfo.InvariantCulture)),
            new("트리거", _triggerCount.ToString(CultureInfo.InvariantCulture)),
            new("거부", _rejectedCount.ToString(CultureInfo.InvariantCulture)),
            new("누락", _droppedCount.ToString(CultureInfo.InvariantCulture)),
            new("상태", _busy ? "처리 중" : "대기"),
            new("최근 결과", _lastFrame is null ? "-" : $"{_lastFrame.Result} ({_lastFrame.Score.ToString("0.000", CultureInfo.InvariantCulture)})"),
        ]);
    }

    private static void PaintRectangle(byte[] pixels, int width, int height, int left, int top, int size, byte value)
    {
        for (var y = top; y < Math.Min(top + size, height); y++)
        {
            pixels.AsSpan((y * width) + left, Math.Min(size, width - left)).Fill(value);
        }
    }

    private void Reject(string reason)
    {
        _rejectedCount++;
        Context.Events.Publish("camera.trigger-rejected", reason, SimEventSeverity.Warning);
    }

    private void Deliver(SimTime triggerTime)
    {
        _busy = false;
        var ng = _options.NgRate > 0 && Context.Random.NextDouble() < _options.NgRate;
        if (Context.Faults.TryFire("drop-frame", out _))
        {
            _droppedCount++;
            Context.Events.Publish("camera.frame-dropped", string.Empty, SimEventSeverity.Warning);
            return;
        }

        if (Context.Faults.TryFire("wrong-result", out _))
        {
            ng = !ng;
        }

        var roll = Context.Random.NextDouble();
        var score = ng ? 0.2 + (0.4 * roll) : 0.8 + (0.2 * roll);
        var result = ng ? InspectionResult.Ng : InspectionResult.Ok;
        var frameNumber = ++_frameNumber;

        var frame = _imageFiles.Length > 0
            ? EncodedFrame(frameNumber, triggerTime, result, score)
            : GeneratedFrame(frameNumber, triggerTime, result, score);
        _lastFrame = frame;
        Context.Events.Publish("camera.frame", $"{frameNumber} {result} {score.ToString("0.000", CultureInfo.InvariantCulture)}");
        FrameReady?.Invoke(frame);
    }

    private CameraFrame EncodedFrame(long frameNumber, SimTime triggerTime, InspectionResult result, double score)
    {
        var file = _imageFiles[(frameNumber - 1) % _imageFiles.Length];
        return new CameraFrame(Id, frameNumber, triggerTime, Context.Scheduler.Now, 0, 0, Path.GetExtension(file).TrimStart('.').ToLowerInvariant(), result, score, () => File.ReadAllBytes(file));
    }

    private CameraFrame GeneratedFrame(long frameNumber, SimTime triggerTime, InspectionResult result, double score)
    {
        var (width, height, seed) = (_options.Width, _options.Height, _patternSeed);

        // Rendering is deferred because most runs never look at pixels. It depends only on its inputs, so it is repeatable.
        byte[] Render()
        {
            var pixels = new byte[width * height];
            var state = seed ^ (ulong)frameNumber;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    state ^= state << 13;
                    state ^= state >> 7;
                    state ^= state << 17;
                    pixels[(y * width) + x] = (byte)(60 + ((x * 80) / width) + (int)(state & 0x0F));
                }
            }

            var part = Math.Min(width, height) / 2;
            var left = (width - part) / 2;
            var top = (height - part) / 2;
            PaintRectangle(pixels, width, height, left, top, part, 190);
            if (result == InspectionResult.Ng)
            {
                PaintRectangle(pixels, width, height, left + (part / 3), top + (part / 3), part / 6, 20);
            }

            return pixels;
        }

        return new CameraFrame(Id, frameNumber, triggerTime, Context.Scheduler.Now, width, height, "Mono8", result, score, Render);
    }
}

/// <summary>Plugin entry point for the virtual camera.</summary>
public sealed class VirtualCameraDriver : IDriver
{
    /// <summary>The device type id.</summary>
    public const string TypeId = "camera.virtual";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("camera.virtual", "가상 카메라", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(TypeId, "카메라", DeviceCategory.Camera, new Dimensions3D(100, 100, 150), []),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var options = config.Bind<CameraOptions>();
        if (!string.IsNullOrWhiteSpace(options.ImageDirectory) && config.BaseDirectory is not null)
        {
            options.ImageDirectory = Path.GetFullPath(options.ImageDirectory, config.BaseDirectory);
        }

        return new VirtualCameraDevice(config.DeviceId, options);
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config) => [];
}
