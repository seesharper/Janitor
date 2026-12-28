using FluentAssertions;

namespace Janitor.Tests;

public class RunOnceScheduleTests
{
    private static readonly DateTime RunAtUtc = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void ShouldReturnPointInTimeAsUtcUntilItHasPassed(DateTimeKind kind)
    {
        var runAt = kind == DateTimeKind.Local ? RunAtUtc.ToLocalTime() : DateTime.SpecifyKind(RunAtUtc, kind);
        var schedule = new RunOnceSchedule(runAt);

        var next = schedule.GetNext(RunAtUtc.AddMinutes(-1));

        schedule.RunAtUtc.Should().Be(RunAtUtc);
        schedule.RunAtUtc.Kind.Should().Be(DateTimeKind.Utc);
        next.Should().Be(RunAtUtc);
        next!.Value.Kind.Should().Be(DateTimeKind.Utc);
        schedule.GetNext(RunAtUtc).Should().Be(RunAtUtc);
        schedule.GetNext(RunAtUtc.AddTicks(1)).Should().BeNull();
    }
}
