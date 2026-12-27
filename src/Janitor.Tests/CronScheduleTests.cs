using FluentAssertions;

namespace Janitor.Tests;

public class CronScheduleTests
{
    // A Monday.
    private static readonly DateTime Monday = new(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("0 14 * * 1", "2026-01-05T13:00:00", "2026-01-05T14:00:00")]
    [InlineData("0  14 *  * 1", "2026-01-05T13:00:00", "2026-01-05T14:00:00")]
    [InlineData("*/10 * * * * *", "2026-01-05T13:00:03", "2026-01-05T13:00:10")]
    [InlineData("@hourly", "2026-01-05T13:30:00", "2026-01-05T14:00:00")]
    public void ShouldSupportFiveAndSixFieldsAndMacros(string expression, string from, string expected)
    {
        var schedule = new CronSchedule(expression);

        var next = schedule.GetNext(ParseUtc(from));

        next.Should().Be(ParseUtc(expected));
        next!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void ShouldReturnOccurrenceAfterGivenTime()
    {
        var schedule = new CronSchedule("0 14 * * 1");

        schedule.GetNext(Monday.AddHours(14)).Should().Be(Monday.AddDays(7).AddHours(14));
    }

    [Fact]
    public void ShouldEvaluateExpressionInUtcByDefault()
    {
        var schedule = new CronSchedule("0 7 * * *");

        schedule.TimeZone.Should().Be(TimeZoneInfo.Utc);
        schedule.GetNext(new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)).Should().Be(new DateTime(2026, 7, 1, 7, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void ShouldEvaluateExpressionInGivenTimeZone()
    {
        var oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        var schedule = new CronSchedule("0 7 * * *", oslo);

        // 07:00 in Oslo is 06:00 UTC in winter (UTC+1) and 05:00 UTC in summer (UTC+2).
        schedule.TimeZone.Should().Be(oslo);
        schedule.GetNext(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Should().Be(new DateTime(2026, 1, 1, 6, 0, 0, DateTimeKind.Utc));
        schedule.GetNext(new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)).Should().Be(new DateTime(2026, 7, 1, 5, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void ShouldExposeExpression()
    {
        new CronSchedule("*/5 * * * *").Expression.Should().Be("*/5 * * * *");
    }

    [Theory]
    [InlineData("Not a cron expression")]
    [InlineData("* * * *")]
    [InlineData("60 * * * *")]
    public void ShouldRejectInvalidExpression(string expression)
    {
        var create = () => new CronSchedule(expression);

        create.Should().Throw<FormatException>();
    }

    [Fact]
    public void ShouldRequireExpression()
    {
        ((Func<CronSchedule>)(() => new CronSchedule(null!))).Should().Throw<ArgumentNullException>();
        ((Func<CronSchedule>)(() => new CronSchedule(" "))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task ShouldExecuteTaskOnEveryOccurrence()
    {
        await using var fixture = new JanitorFixture();
        var counter = new Counter();
        fixture.Schedule("Cron", () => counter.Increment(), new CronSchedule("*/10 * * * * *"));

        for (var occurrence = 1; occurrence <= 3; occurrence++)
        {
            var due = await fixture.AdvanceToNextOccurrence("Cron");
            due.Should().Be(JanitorFixture.StartTime.UtcDateTime.AddSeconds(10 * occurrence));
            await counter.WaitFor(occurrence);
        }
    }

    [Fact]
    public async Task ShouldExposeScheduleOfTask()
    {
        await using var fixture = new JanitorFixture(start: false);
        var schedule = new CronSchedule("0 14 * * 1");

        fixture.Schedule("Cron", () => { }, schedule);

        fixture.GetTask("Cron").Schedule.Should().BeSameAs(schedule);
    }

    private static DateTime ParseUtc(string value) => DateTime.SpecifyKind(DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
}
