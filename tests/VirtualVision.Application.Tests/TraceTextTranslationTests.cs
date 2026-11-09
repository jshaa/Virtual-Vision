using VirtualVision.Application.Running;
using VirtualVision.Infrastructure.Localization;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>
/// Text recorded in the trace stays Korean; it is translated only where it is shown, by matching the Korean patterns.
/// </summary>
public sealed class TraceTextTranslationTests
{
    [Theory]
    [InlineData("검사: 제한 시간 8000ms 초과", "검사: time limit of 8000 ms exceeded")]
    [InlineData("실패로 중단: 검사: 제한 시간 8000ms 초과", "Stopped on failure: 검사: time limit of 8000 ms exceeded")]
    [InlineData("진행 불가: '이송' 단계를 끝낼 이벤트가 없습니다.", "Stalled: nothing can finish step '이송'.")]
    [InlineData("X축 알람 상태입니다 (SERVO).", "Axis X is in alarm (SERVO).")]
    [InlineData("100 mm, 0 mm/s, Idle, 원점완료", "100 mm, 0 mm/s, Idle, homed")]
    [InlineData("입력 3 = True", "Input 3 = True")]
    [InlineData("리셋됨", "Reset done")]
    [InlineData("사용자 중단", "Aborted by the user")]
    public void KnownPatterns_AreShownInEnglish(string korean, string english)
    {
        using var scope = Loc.Scope(Loc.English);

        Assert.Equal(english, Loc.TranslateText(korean));
    }

    [Theory]
    [InlineData("완전히 새로운 문장입니다")]
    [InlineData("tcp.rx #1 HELLO")]
    [InlineData("")]

    // Screen formats such as "{0:0.0}초" and "{0} 안정화 시험" are not message patterns, so look-alikes stay untouched.
    [InlineData("대기 시간 3초")]
    [InlineData("라인 B 안정화 시험")]
    [InlineData("사이클 7: 확인 필요")]
    public void UnknownOrNonKoreanText_IsShownAsItIs(string text)
    {
        using var scope = Loc.Scope(Loc.English);

        Assert.Equal(text, Loc.TranslateText(text));
    }

    [Fact]
    public void KoreanScreen_ShowsTheTextUnchanged()
    {
        Assert.Equal("검사: 제한 시간 8000ms 초과", Loc.TranslateText("검사: 제한 시간 8000ms 초과"));
    }

    [Fact]
    public void ReportSummary_IsInEnglish_ButTheRunsDataIsNot()
    {
        var project = Projects.ProjectStore.Load(ScenarioTests.SamplePath("line-a.vvproj"));
        var scenario = Scenarios.ScenarioDefinition.Load(ScenarioTests.SamplePath("pick-and-place.scenario.json"));
        var session = SimulationSession.Create(project, ScenarioTests.Registry(), 3, Path.GetDirectoryName(ScenarioTests.SamplePath("line-a.vvproj")));
        try
        {
            using var scope = Loc.Scope(Loc.English);
            var result = session.RunToCompletion(scenario, 3);
            var summary = ReportWriter.Summarize(result);

            Assert.Contains("Scenario", summary, StringComparison.Ordinal);
            Assert.Contains("bottleneck", summary, StringComparison.Ordinal);
            Assert.DoesNotContain("평균", summary, StringComparison.Ordinal);
            Assert.Equal("검사 후 이송", result.ScenarioName);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
