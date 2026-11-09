using System.Globalization;
using System.Text.Json.Nodes;
using VirtualVision.Abstractions;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Projects;

/// <summary>A reversible change to a project.</summary>
public interface IEditCommand
{
    /// <summary>Text shown in the undo menu.</summary>
    string Description { get; }

    /// <summary>Applies the change.</summary>
    void Apply();

    /// <summary>Reverts the change.</summary>
    void Revert();
}

/// <summary>
/// All layout editing goes through here so that every change can be undone and the dirty state stays correct. Holds no UI
/// types, so editor behavior can be tested without a window. Not thread-safe: use from one thread.
/// </summary>
public sealed class ProjectEditor
{
    private readonly Stack<IEditCommand> _undo = new();
    private readonly Stack<IEditCommand> _redo = new();
    private int _savedRevision;
    private int _revision;

    /// <summary>Starts editing a project.</summary>
    /// <param name="project">The project.</param>
    /// <param name="filePath">Where it was loaded from, if anywhere.</param>
    public ProjectEditor(ProjectDefinition project, string? filePath = null)
    {
        Project = project;
        FilePath = filePath;
    }

    /// <summary>Raised after any change, including undo and redo.</summary>
    public event Action? Changed;

    /// <summary>The project being edited.</summary>
    public ProjectDefinition Project { get; }

    /// <summary>The file this project is saved in, if any.</summary>
    public string? FilePath { get; private set; }

    /// <summary>True when there are changes not yet saved.</summary>
    public bool IsDirty => _revision != _savedRevision;

    /// <summary>Counts changes, including undo and redo. A different value means the project changed.</summary>
    public int Revision => _revision;

    /// <summary>Marks the project as having unsaved changes, such as one restored from a recovery copy.</summary>
    public void MarkUnsaved()
    {
        _savedRevision = -1;
        Changed?.Invoke();
    }

    /// <summary>True when something can be undone.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>True when something can be redone.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Description of the next undo.</summary>
    public string? UndoDescription => _undo.Count > 0 ? _undo.Peek().Description : null;

    /// <summary>Applies a change and makes it undoable.</summary>
    /// <param name="command">The change.</param>
    public void Execute(IEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Apply();
        _undo.Push(command);
        _redo.Clear();
        _revision++;

        // A revision reached by undo and then diverged from can never match the saved state again.
        if (_savedRevision >= _revision)
        {
            _savedRevision = -1;
        }

        Changed?.Invoke();
    }

    /// <summary>Reverts the last change.</summary>
    public void Undo()
    {
        if (_undo.TryPop(out var command))
        {
            command.Revert();
            _redo.Push(command);
            _revision--;
            Changed?.Invoke();
        }
    }

    /// <summary>Reapplies the last undone change.</summary>
    public void Redo()
    {
        if (_redo.TryPop(out var command))
        {
            command.Apply();
            _undo.Push(command);
            _revision++;
            Changed?.Invoke();
        }
    }

    /// <summary>Records that the current state is saved.</summary>
    /// <param name="filePath">The file it was saved in.</param>
    public void MarkSaved(string filePath)
    {
        FilePath = filePath;
        _savedRevision = _revision;
        Changed?.Invoke();
    }

    /// <summary>Picks a device id not yet used in the project, such as "camera1".</summary>
    /// <param name="prefix">The id's prefix.</param>
    /// <returns>The new id.</returns>
    public string NextDeviceId(string prefix)
    {
        for (var i = 1; ; i++)
        {
            var id = prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!Project.Devices.Exists(d => d.Id == id))
            {
                return id;
            }
        }
    }

    /// <summary>Adds a device of a given type at a position, with that type's default faces.</summary>
    /// <param name="type">The device type.</param>
    /// <param name="x">Position along X, in millimeters.</param>
    /// <param name="y">Position along Y, in millimeters.</param>
    /// <returns>The new device.</returns>
    public DeviceDefinition AddDevice(DeviceTypeDescriptor type, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(type);
        var prefix = type.Category.ToString().ToLowerInvariant();
        var id = NextDeviceId(prefix);
        var device = new DeviceDefinition
        {
            Id = id,
            Type = type.Id,
            DisplayName = $"{Loc.T(type.DisplayName)} {id[prefix.Length..]}",
            Pose = new Pose { X = x, Y = y },
            Faces = type.DefaultProtocols.Select(p => new FaceDefinition { Protocol = p, Settings = new JsonObject() }).ToList(),
        };
        Execute(new DelegateCommand(
            $"{device.DisplayName} 추가",
            () => Project.Devices.Add(device),
            () => Project.Devices.Remove(device)));
        return device;
    }

    /// <summary>Adds a device with a CAD model as one undoable step.</summary>
    /// <param name="type">The device type.</param>
    /// <param name="model">The model, including its real size.</param>
    /// <param name="displayName">The device's name.</param>
    /// <param name="x">Position along X, in millimeters.</param>
    /// <param name="y">Position along Y, in millimeters.</param>
    /// <returns>The new device.</returns>
    public DeviceDefinition AddDeviceWithModel(DeviceTypeDescriptor type, ModelReference model, string displayName, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(type);
        var prefix = type.Category == DeviceCategory.Other ? "equipment" : type.Category.ToString().ToLowerInvariant();
        var device = new DeviceDefinition
        {
            Id = NextDeviceId(prefix),
            Type = type.Id,
            DisplayName = displayName,
            Pose = new Pose { X = x, Y = y },
            Faces = type.DefaultProtocols.Select(p => new FaceDefinition { Protocol = p, Settings = new JsonObject() }).ToList(),
            Model = model,
        };
        Execute(new DelegateCommand(
            $"{displayName} 추가",
            () => Project.Devices.Add(device),
            () => Project.Devices.Remove(device)));
        return device;
    }

    /// <summary>Removes devices. One undo restores them all, in their original positions in the list.</summary>
    /// <param name="deviceIds">The devices to remove.</param>
    public void RemoveDevices(IEnumerable<string> deviceIds)
    {
        var removed = Project.Devices.Select((d, i) => (Device: d, Index: i)).Where(x => deviceIds.Contains(x.Device.Id)).ToList();
        if (removed.Count == 0)
        {
            return;
        }

        Execute(new DelegateCommand(
            removed.Count == 1 ? $"{removed[0].Device.DisplayName} 삭제" : $"디바이스 {removed.Count}개 삭제",
            () =>
            {
                foreach (var (device, _) in removed)
                {
                    Project.Devices.Remove(device);
                }
            },
            () =>
            {
                foreach (var (device, index) in removed)
                {
                    Project.Devices.Insert(index, device);
                }
            }));
    }

    /// <summary>Changes the poses of devices as one undoable step, such as after a group drag.</summary>
    /// <param name="poses">The new pose by device id.</param>
    /// <param name="description">Text for the undo menu.</param>
    public void SetPoses(IReadOnlyDictionary<string, Pose> poses, string description = "이동")
    {
        ArgumentNullException.ThrowIfNull(poses);
        var changes = Project.Devices
            .Where(d => poses.ContainsKey(d.Id))
            .Select(d => (Device: d, Before: d.Pose, After: poses[d.Id].Clone()))
            .ToList();
        if (changes.Count == 0)
        {
            return;
        }

        Execute(new DelegateCommand(
            description,
            () => changes.ForEach(c => c.Device.Pose = c.After.Clone()),
            () => changes.ForEach(c => c.Device.Pose = c.Before.Clone())));
    }

    /// <summary>Renames a device for display.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="displayName">The new name.</param>
    public void Rename(string deviceId, string displayName)
    {
        var device = Find(deviceId);
        var before = device.DisplayName;
        if (before != displayName)
        {
            Execute(new DelegateCommand("이름 변경", () => device.DisplayName = displayName, () => device.DisplayName = before));
        }
    }

    /// <summary>Replaces a device's settings from JSON text.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="settingsJson">The settings as a JSON object. Blank clears them.</param>
    /// <exception cref="System.Text.Json.JsonException">The text is not valid JSON.</exception>
    /// <exception cref="InvalidOperationException">The text is not a JSON object.</exception>
    public void SetSettings(string deviceId, string settingsJson)
    {
        var device = Find(deviceId);
        JsonObject? after = null;
        if (!string.IsNullOrWhiteSpace(settingsJson))
        {
            after = JsonNode.Parse(settingsJson, documentOptions: new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject();
        }

        var before = device.Settings;
        Execute(new DelegateCommand("설정 변경", () => device.Settings = after, () => device.Settings = before));
    }

    /// <summary>Sets or clears a device's 3D model.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="model">The model, or null for the default shape.</param>
    public void SetModel(string deviceId, ModelReference? model)
    {
        var device = Find(deviceId);
        var before = device.Model;
        Execute(new DelegateCommand("3D 모델 변경", () => device.Model = model, () => device.Model = before));
    }

    private DeviceDefinition Find(string deviceId) =>
        Project.Devices.Find(d => d.Id == deviceId) ?? throw new KeyNotFoundException($"No device '{deviceId}'.");

    private sealed class DelegateCommand(string description, Action apply, Action revert) : IEditCommand
    {
        public string Description { get; } = description;

        public void Apply() => apply();

        public void Revert() => revert();
    }
}

/// <summary>A layout problem to show the user. These are warnings: they never stop a run.</summary>
/// <param name="DeviceA">One of the devices involved.</param>
/// <param name="DeviceB">The other device involved.</param>
/// <param name="Message">What is wrong.</param>
public sealed record LayoutIssue(string DeviceA, string DeviceB, string Message);

/// <summary>Checks a layout for physical conflicts using each device's real footprint and rotation.</summary>
public static class LayoutValidator
{
    /// <summary>
    /// Finds devices below the floor, overlapping devices, and devices closer than the clearance. Two devices conflict
    /// only when their height ranges also meet, so a camera mounted above a table is not reported. A device below the
    /// floor is reported with its own id as both <see cref="LayoutIssue.DeviceA"/> and <see cref="LayoutIssue.DeviceB"/>.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="footprintOf">Gets the size of a device, or null if its type is unknown.</param>
    /// <param name="clearanceMm">Required gap between devices.</param>
    /// <returns>The problems found.</returns>
    public static IReadOnlyList<LayoutIssue> Validate(ProjectDefinition project, Func<DeviceDefinition, Dimensions3D?> footprintOf, double clearanceMm = 0)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(footprintOf);
        var placed = new List<(DeviceDefinition Device, Dimensions3D Size)>();
        var issues = new List<LayoutIssue>();
        foreach (var device in project.Devices)
        {
            if (device.Pose.Z < 0)
            {
                issues.Add(new LayoutIssue(device.Id, device.Id, Loc.F("{0}이(가) 바닥(Z=0)보다 {1:0.#}mm 아래에 있습니다.", device.DisplayName, -device.Pose.Z)));
            }

            if (footprintOf(device) is { } size)
            {
                placed.Add((device, size));
            }
        }

        for (var i = 0; i < placed.Count; i++)
        {
            for (var j = i + 1; j < placed.Count; j++)
            {
                var (a, sizeA) = placed[i];
                var (b, sizeB) = placed[j];
                if (!SharesHeight(a.Pose, sizeA, b.Pose, sizeB))
                {
                    continue;
                }

                if (Overlaps(a.Pose, sizeA, b.Pose, sizeB, 0))
                {
                    issues.Add(new LayoutIssue(a.Id, b.Id, Loc.F("{0}와(과) {1}의 외곽이 겹칩니다.", a.DisplayName, b.DisplayName)));
                }
                else if (clearanceMm > 0 && Overlaps(a.Pose, sizeA, b.Pose, sizeB, clearanceMm))
                {
                    issues.Add(new LayoutIssue(a.Id, b.Id, Loc.F("{0}와(과) {1}의 간격이 {2:0}mm보다 좁습니다.", a.DisplayName, b.DisplayName, clearanceMm)));
                }
            }
        }

        return issues;
    }

    /// <summary>Tests whether two rotated rectangles overlap, using the separating axis theorem.</summary>
    /// <param name="poseA">First rectangle's center and rotation.</param>
    /// <param name="sizeA">First rectangle's size.</param>
    /// <param name="poseB">Second rectangle's center and rotation.</param>
    /// <param name="sizeB">Second rectangle's size.</param>
    /// <param name="gapMm">Extra distance that also counts as overlapping.</param>
    /// <returns>True when they are closer than the gap.</returns>
    public static bool Overlaps(Pose poseA, Dimensions3D sizeA, Pose poseB, Dimensions3D sizeB, double gapMm)
    {
        ArgumentNullException.ThrowIfNull(poseA);
        ArgumentNullException.ThrowIfNull(poseB);
        var (ax, ay) = Direction(poseA.YawDeg);
        var (bx, by) = Direction(poseB.YawDeg);
        var dx = poseB.X - poseA.X;
        var dy = poseB.Y - poseA.Y;
        var axes = new[] { (ax, ay), (-ay, ax), (bx, by), (-by, bx) };
        foreach (var (nx, ny) in axes)
        {
            var distance = Math.Abs((dx * nx) + (dy * ny));
            var reachA = (sizeA.WidthMm / 2 * Math.Abs((ax * nx) + (ay * ny))) + (sizeA.DepthMm / 2 * Math.Abs((-ay * nx) + (ax * ny)));
            var reachB = (sizeB.WidthMm / 2 * Math.Abs((bx * nx) + (by * ny))) + (sizeB.DepthMm / 2 * Math.Abs((-by * nx) + (bx * ny)));
            if (distance >= reachA + reachB + gapMm)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Tests whether two devices occupy some of the same height. Each spans from its pose's Z (its base) up by its height.
    /// Touching, such as a part resting on a table top, does not count.
    /// </summary>
    /// <param name="poseA">First device's pose.</param>
    /// <param name="sizeA">First device's size.</param>
    /// <param name="poseB">Second device's pose.</param>
    /// <param name="sizeB">Second device's size.</param>
    /// <returns>True when their height ranges overlap.</returns>
    public static bool SharesHeight(Pose poseA, Dimensions3D sizeA, Pose poseB, Dimensions3D sizeB)
    {
        ArgumentNullException.ThrowIfNull(poseA);
        ArgumentNullException.ThrowIfNull(poseB);

        // A flat device still takes up space; without a minimum two flat devices at the same height would never meet.
        const double MinHeightMm = 1;
        var topA = poseA.Z + Math.Max(sizeA.HeightMm, MinHeightMm);
        var topB = poseB.Z + Math.Max(sizeB.HeightMm, MinHeightMm);
        return poseA.Z < topB && poseB.Z < topA;
    }

    private static (double X, double Y) Direction(double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        return (Math.Cos(radians), Math.Sin(radians));
    }
}
