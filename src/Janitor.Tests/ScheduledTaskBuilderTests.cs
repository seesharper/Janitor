using FluentAssertions;

namespace Janitor.Tests;

public class ScheduledTaskBuilderTests
{
    private static readonly TimeZoneInfo Oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

    [Fact]
    public async Task ShouldScheduleTaskWithCronSchedule()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithCronSchedule("0 14 * * 1", Oslo).WithScheduledTask(() => { }));

        var schedule = fixture.GetTask("Task").Schedule.Should().BeOfType<CronSchedule>().Subject;
        schedule.Expression.Should().Be("0 14 * * 1");
        schedule.TimeZone.Should().Be(Oslo);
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

        var schedule = fixture.GetTask("Task").Schedule.Should().BeOfType<RunOnceSchedule>().Subject;
        schedule.GetNext(JanitorFixture.StartTime.UtcDateTime).Should().Be(runAt);
    }

    [Fact]
    public async Task ShouldValidateScheduleWhenTaskIsScheduled()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithName("Task").WithCronSchedule("Not a cron expression").WithScheduledTask(() => { })))
            .Should().Throw<FormatException>();
        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithName("Task").WithIntervalSchedule(TimeSpan.Zero).WithScheduledTask(() => { })))
            .Should().Throw<ArgumentOutOfRangeException>();
        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithName("Task").WithScheduledTask(() => { })))
            .Should().Throw<InvalidOperationException>().WithMessage("*WithSchedule, WithCronSchedule, WithIntervalSchedule or WithRunOnceSchedule*");
        fixture.Janitor.Should().BeEmpty();
    }
}
