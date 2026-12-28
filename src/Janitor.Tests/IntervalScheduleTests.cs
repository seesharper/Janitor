using FluentAssertions;

namespace Janitor.Tests;

public class IntervalScheduleTests
{
    [Fact]
    public void ShouldReturnPointInTimeOneIntervalLater()
    {
        var schedule = new IntervalSchedule(TimeSpan.FromMinutes(5));
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        schedule.Interval.Should().Be(TimeSpan.FromMinutes(5));
        schedule.GetNext(now).Should().Be(now.AddMinutes(5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ShouldRejectIntervalThatIsNotPositive(int seconds)
    {
        var create = () => new IntervalSchedule(TimeSpan.FromSeconds(seconds));

        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ShouldReturnLatestPointInTimeWhenIntervalIsTooLongToRepresent()
    {
        var schedule = new IntervalSchedule(TimeSpan.MaxValue);

        var next = schedule.GetNext(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));

        next.Should().Be(DateTime.MaxValue);
        next!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task ShouldNeverExecuteTaskWhenIntervalIsTooLongToRepresent()
    {
        await using var fixture = new JanitorFixture();
        var counter = new Counter();

        fixture.Schedule("Never", () => counter.Increment(), new IntervalSchedule(TimeSpan.MaxValue));

        var task = fixture.GetTask("Never");
        await Wait.Until(() => task.NextOccurrence == DateTime.MaxValue, $"the next occurrence to be {DateTime.MaxValue} (it is {task.NextOccurrence})");
        task.State.Should().Be(TaskState.Scheduled);
        counter.Count.Should().Be(0);
    }

    [Fact]
    public async Task ShouldMeasureIntervalFromWhenExecutionCompleted()
    {
        await using var fixture = new JanitorFixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Schedule("Interval", async () =>
        {
            started.TrySetResult();
            await gate.Task;
        }, new IntervalSchedule(TimeSpan.FromMinutes(1)));
        var task = fixture.GetTask("Interval");

        await fixture.AdvanceToNextOccurrence("Interval");
        await started.Task.WaitAsync(JanitorFixture.Timeout);
        fixture.Time.Advance(TimeSpan.FromSeconds(30));
        gate.SetResult();

        // Executed at 12:01 and completed at 12:01:30.
        var expected = JanitorFixture.StartTime.UtcDateTime.AddMinutes(2.5);
        await Wait.Until(() => task.NextOccurrence == expected, $"the next occurrence to be {expected} (it is {task.NextOccurrence})");
    }
}
