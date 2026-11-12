using System.Text;
using VirtualVision.Infrastructure.Programs;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

public sealed class LogFollowerTests
{
    [Fact]
    public void NewLines_AreThoseAfterTheSharedPart_EvenWhenOldLinesScrolledAway()
    {
        Assert.Equal(["c"], LogFollower.NewLines(["a", "b"], ["a", "b", "c"]));
        Assert.Equal(["d", "e"], LogFollower.NewLines(["a", "b", "c"], ["b", "c", "d", "e"]));
        Assert.Equal(["x"], LogFollower.NewLines(["a", "b"], ["x"]));
        Assert.Equal(["a", "b"], LogFollower.NewLines([], ["a", "b"]));
        Assert.Empty(LogFollower.NewLines(["a", "b"], ["a", "b"]));
    }

    [Fact]
    public void NewLines_PreferTheLongestOverlap_SoRepeatedLinesAreNotLost()
    {
        Assert.Equal(["OK"], LogFollower.NewLines(["OK", "OK"], ["OK", "OK", "OK"]));
    }

    [Fact]
    public void FileFollower_ReturnsCompleteLinesOnce_AndStartsOverWhenTheFileIsReplaced()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var korean = Encoding.GetEncoding("ks_c_5601-1987");
        var path = Path.Combine(Path.GetTempPath(), $"vv-log-{Environment.ProcessId}-{Environment.TickCount64}.txt");
        try
        {
            var follower = new FileLogFollower(path, korean);
            Assert.Empty(follower.ReadNew());

            File.WriteAllBytes(path, korean.GetBytes("시작\r\n연결 중"));
            Assert.Equal(["시작"], follower.ReadNew());

            File.AppendAllText(path, " 완료\r\n", korean);
            Assert.Equal(["연결 중 완료"], follower.ReadNew());
            Assert.Empty(follower.ReadNew());

            File.WriteAllText(path, "new\n", korean);
            Assert.Equal(["new"], follower.ReadNew());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
