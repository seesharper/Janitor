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
    public async Task ShouldPlaceTaskInDefaultCategoryWhenNoCategoryIsGiven()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithIntervalSchedule(TimeSpan.FromMinutes(1)).WithScheduledTask(() => { }));

        fixture.GetTask("Task").Category.Should().Be("Default").And.Be(ScheduledTask.DefaultCategory);
    }

    [Fact]
    public async Task ShouldIncludeCategoryWhenEnumeratingTasks()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Janitor
            .Schedule(builder => builder.WithName("SendEmails").WithCategory("Notifications").WithIntervalSchedule(TimeSpan.FromMinutes(1)).WithScheduledTask(() => { }))
            .Schedule(builder => builder.WithName("SendSms").WithCategory("Notifications").WithIntervalSchedule(TimeSpan.FromMinutes(1)).WithScheduledTask(() => { }))
            .Schedule(builder => builder.WithName("CleanUp").WithIntervalSchedule(TimeSpan.FromMinutes(1)).WithScheduledTask(() => { }));

        var tasksByCategory = fixture.Janitor.GroupBy(task => task.Category).ToDictionary(category => category.Key, category => category.Select(task => task.Name).Order().ToArray());
        tasksByCategory.Should().BeEquivalentTo(new Dictionary<string, string[]>
        {
            ["Notifications"] = ["SendEmails", "SendSms"],
            [ScheduledTask.DefaultCategory] = ["CleanUp"],
        });
    }

    [Fact]
    public async Task ShouldRejectMissingCategory()
    {
        await using var fixture = new JanitorFixture(start: false);

        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithCategory(null!))).Should().Throw<ArgumentNullException>();
        fixture.Invoking(f => f.Janitor.Schedule(builder => builder.WithCategory(" "))).Should().Throw<ArgumentException>();

        fixture.Janitor.Should().BeEmpty();
    }

    [Fact]
    public async Task ShouldReplaceTaskWithSameNameInAnotherCategory()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithCategory("First").WithIntervalSchedule(TimeSpan.FromMinutes(1)).WithScheduledTask(() => { }));
        var replacedTask = fixture.GetTask("Task");

        fixture.Janitor.Schedule(builder => builder.WithName("Task").WithCategory("Second").WithIntervalSchedule(TimeSpan.FromMinutes(1)).WithScheduledTask(() => { }));

        fixture.Janitor.Should().ContainSingle().Which.Category.Should().Be("Second");
        await replacedTask.UntilState(TaskState.Deleted);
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
