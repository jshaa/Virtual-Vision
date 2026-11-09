using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>Where a build stands against its test period.</summary>
public enum TestBuildState
{
    /// <summary>Not a test build, or one without an end date. Nothing to show.</summary>
    Unlimited,

    /// <summary>A test build well inside its period.</summary>
    Active,

    /// <summary>A test build close to its end date. Warn, but allow everything.</summary>
    EndingSoon,

    /// <summary>A test build past its end date. Projects open, edit and save, but simulations do not run.</summary>
    Ended,
}

/// <summary>The result of checking a build's test period.</summary>
/// <param name="State">Where the build stands.</param>
/// <param name="LastDay">The last day it may run simulations, or null when unlimited.</param>
/// <param name="DaysLeft">Days left including today. Zero or less once ended.</param>
/// <param name="Message">Text to show the user, or empty when there is nothing to say.</param>
public sealed record TestBuildStatus(TestBuildState State, DateOnly? LastDay, int DaysLeft, string Message)
{
    /// <summary>True while simulations may run.</summary>
    public bool CanRun => State != TestBuildState.Ended;
}

/// <summary>
/// The time limit of builds given to outside testers. Independent of licensing, which is not decided yet: a test build
/// stops running simulations after its end date whatever license is installed, and saved work stays usable. It keeps
/// honest testers on a current build; it is not copy protection, and a changed PC clock defeats it.
/// </summary>
public static class TestBuildPolicy
{
    /// <summary>Days before the end date from which the user is warned.</summary>
    public const int WarningDays = 14;

    /// <summary>Checks a build against the current date.</summary>
    /// <param name="product">The build.</param>
    /// <param name="utcNow">The current time.</param>
    /// <returns>Where the build stands.</returns>
    public static TestBuildStatus Evaluate(ProductInfo product, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (!product.IsTestBuild || product.TestExpires is not { } lastDay)
        {
            return new TestBuildStatus(TestBuildState.Unlimited, null, int.MaxValue, string.Empty);
        }

        var today = DateOnly.FromDateTime(utcNow.UtcDateTime);
        var daysLeft = lastDay.DayNumber - today.DayNumber + 1;
        if (daysLeft <= 0)
        {
            return new TestBuildStatus(TestBuildState.Ended, lastDay, daysLeft,
                Loc.F("테스트 버전의 사용 기간이 {0:yyyy-MM-dd}에 끝났습니다. 프로젝트를 열고 저장할 수는 있지만 시뮬레이션은 실행할 수 없습니다. 새 테스트 버전을 받아 설치하세요.", lastDay));
        }

        if (daysLeft <= WarningDays)
        {
            return new TestBuildStatus(TestBuildState.EndingSoon, lastDay, daysLeft,
                Loc.F("테스트 버전의 사용 기간이 {0}일 남았습니다 ({1:yyyy-MM-dd}까지). 새 테스트 버전을 받아 설치하세요.", daysLeft, lastDay));
        }

        return new TestBuildStatus(TestBuildState.Active, lastDay, daysLeft, string.Empty);
    }
}
