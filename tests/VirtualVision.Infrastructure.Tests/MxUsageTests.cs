using System.Text;
using VirtualVision.Infrastructure.Mx;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>Programs that call MX Component are told apart from those that do not, without running them.</summary>
public sealed class MxUsageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"vv-mxusage-{Environment.ProcessId}-{Guid.NewGuid():N}");

    public MxUsageTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Program(byte[] content, string name = "app.exe")
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] With(string text, Encoding encoding) =>
        [.. Encoding.ASCII.GetBytes("MZ header "), .. encoding.GetBytes(text), .. Encoding.ASCII.GetBytes(" rest")];

    [Fact]
    public void AProgIdInTheProgram_IsFound_AsAsciiOrUtf16()
    {
        Assert.True(MxUsage.UsesMxComponent(Program(With("ActUtlType.ActUtlType", Encoding.ASCII), "vb6.exe")));
        Assert.True(MxUsage.UsesMxComponent(Program(With("ActProgType64.ActProgWrap", Encoding.Unicode), "late.exe")));
    }

    [Fact]
    public void AnInteropAssemblyBesideTheProgram_IsFoundByItsName()
    {
        var program = Program(With("nothing to see", Encoding.ASCII));
        File.WriteAllBytes(Path.Combine(_root, "Interop.ActUtlTypeLib.dll"), [1, 2, 3]);

        Assert.True(MxUsage.UsesMxComponent(program));
    }

    [Fact]
    public void ALibraryBesideTheProgram_ThatNamesTheClass_IsFound()
    {
        var program = Program(With("nothing to see", Encoding.ASCII));
        File.WriteAllBytes(Path.Combine(_root, "Plc.dll"), With("ActUtlTypeLib.ActUtlTypeClass", Encoding.ASCII));

        Assert.True(MxUsage.UsesMxComponent(program));
    }

    [Fact]
    public void AProgramWithoutMxComponent_IsNotFound_NorOneThatDoesNotExist()
    {
        var program = Program(With("Modbus TCP 127.0.0.1:502", Encoding.ASCII));
        File.WriteAllText(Path.Combine(_root, "settings.txt"), "ActUtlType");
        Program(With("ActUtlType.ActUtlType", Encoding.ASCII), "other-tool.exe");

        Assert.False(MxUsage.UsesMxComponent(program));
        Assert.False(MxUsage.UsesMxComponent(Path.Combine(_root, "missing.exe")));
    }

    [Fact]
    public void AProgramThatChanges_IsReadAgain()
    {
        var program = Program(With("nothing to see", Encoding.ASCII));
        Assert.False(MxUsage.UsesMxComponent(program));

        File.WriteAllBytes(program, With("ActUtlType.ActUtlType and more", Encoding.ASCII));
        File.SetLastWriteTimeUtc(program, DateTime.UtcNow.AddMinutes(1));

        Assert.True(MxUsage.UsesMxComponent(program));
    }
}
