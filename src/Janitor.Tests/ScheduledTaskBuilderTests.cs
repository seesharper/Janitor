using FluentAssertions;

namespace Janitor.Tests;

public class ScheduledTaskBuilderTests
{
    [Fact]
    public async Task ShouldScheduleTaskWithCronSchedule()
    {
        await using var fixture = new JanitorFixture(start: false);
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithCronSchedule("0 14 * * 1", oslo).WithScheduledTask(() => { }));

        var schedule = fixture.GetTask("Task").Schedule.Should().BeOfType<CronSchedule>().Subject;
        schedule.Expression.Should().Be("0 14 * * 1");
        schedule.TimeZone.Should().Be(oslo);
    }

    [Fact]
    public async Task ShouldEvaluateCronScheduleInUtcByDefault()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithCronSchedule("0 14 * * 1").WithScheduledTask(() => { }));

        fixture.GetTask("Task").Schedule.Should().BeOfType<CronSchedule>().Which.TimeZone.Should().Be(TimeZoneInfo.Utc);
    }

    [Fact]
    public async Task ShouldScheduleTaskWithIntervalSchedule()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithIntervalSchedule(TimeSpan.FromMinutes(5)).WithScheduledTask(() => { }));

        fixture.GetTask("Task").Schedule.Should().BeOfType<IntervalSchedule>().Which.Interval.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task ShouldScheduleTaskWithRunOnceSchedule()
    {
        await using var fixture = new JanitorFixture(start: false);
        var runAt = JanitorFixture.StartTime.UtcDateTime.AddHours(1);

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithRunOnceSchedule(runAt).WithScheduledTask(() => { }));

        fixture.GetTask("Task").Schedule.Should().BeOfType<RunOnceSchedule>().Which.RunAtUtc.Should().Be(runAt);
    }

    [Fact]
    public async Task ShouldRejectInvalidCronExpressionWhenTaskIsScheduled()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithName("Task").WithCronSchedule("Not a cron expression").WithScheduledTask(() => { })))
            .Should().Throw<FormatException>();

        fixture.Janitor.Should().BeEmpty();
    }

    [Fact]
    public async Task ShouldRejectIntervalThatIsNotPositiveWhenTaskIsScheduled()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithName("Task").WithIntervalSchedule(TimeSpan.Zero).WithScheduledTask(() => { })))
            .Should().Throw<ArgumentOutOfRangeException>();

        fixture.Janitor.Should().BeEmpty();
    }
}
