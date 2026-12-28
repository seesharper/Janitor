using System.Collections;
using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Janitor.Tests;

public class SchedulerTests
{
    private const string TaskName = "TestTask";

    private readonly Counter _counter = new();
    private readonly StateRecorder _recorder = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private delegate Task RefParameterTask(ref int value);

    // Signals that it has started and waits for the gate, ignoring its cancellation token.
    private async Task BlockingTask()
    {
        _counter.Increment();
        _started.TrySetResult();
        await _gate.Task;
    }

    // Signals that it has started and waits until its cancellation token is cancelled.
    private async Task WaitForCancellationTask(CancellationToken cancellationToken)
    {
        _counter.Increment();
        _started.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    [Fact]
    public async Task ShouldInvokeScheduledTask()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, (SampleDependency sampleDependency, CancellationToken cancellationToken) => _counter.Increment());

        await fixture.AdvanceToNextOccurrence(TaskName);

        await _counter.WaitFor(1);
    }

    [Fact]
    public async Task ShouldInvokeScheduledTaskOnEveryOccurrence()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment());

        for (var occurrence = 1; occurrence <= 3; occurrence++)
        {
            var due = await fixture.AdvanceToNextOccurrence(TaskName);
            due.Should().Be(JanitorFixture.StartTime.UtcDateTime + (occurrence * JanitorFixture.DefaultInterval));
            await _counter.WaitFor(occurrence);
        }
    }

    [Fact]
    public async Task ShouldExposeNextOccurrence()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => { });
        var task = fixture.GetTask(TaskName);

        await Wait.Until(
            () => task.NextOccurrence == JanitorFixture.StartTime.UtcDateTime + JanitorFixture.DefaultInterval,
            "the next occurrence to be reported");
        task.NextOccurrence!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task ShouldSupportSynchronousAndAsynchronousDelegates()
    {
        await using var fixture = new JanitorFixture(start: false);
        Delegate[] delegates =
        [
            () => _counter.Increment(),
            () => { _counter.Increment(); return Task.CompletedTask; },
            async () => { await Task.Yield(); _counter.Increment(); return 42; },
            () => { _counter.Increment(); return ValueTask.CompletedTask; },
            () => { _counter.Increment(); return ValueTask.FromResult(42); },
        ];

        for (var i = 0; i < delegates.Length; i++)
        {
            fixture.Schedule($"Task{i}", delegates[i]);
            await fixture.Janitor.Run($"Task{i}");
        }

        _counter.Count.Should().Be(delegates.Length);
    }

    [Fact]
    public async Task ShouldRejectUnsupportedDelegates()
    {
        await using var fixture = new JanitorFixture(start: false);

        Action asyncVoid = async () => await Task.Yield();
        fixture.Invoking(f => f.Schedule(TaskName, asyncVoid)).Should().Throw<ArgumentException>().WithMessage("*async void*");
        fixture.Invoking(f => f.Schedule(TaskName, () => 42)).Should().Throw<ArgumentException>().WithMessage("*must return*");
        fixture.Invoking(f => f.Schedule(TaskName, () => { }, stateHandler: () => "Not a task")).Should().Throw<ArgumentException>().WithMessage("*must return*");
        fixture.Invoking(f => f.Schedule(TaskName, (RefParameterTask)((ref int value) => Task.CompletedTask))).Should().Throw<ArgumentException>().WithMessage("*by reference*");
        fixture.Janitor.Should().BeEmpty();
    }

    [Fact]
    public async Task ShouldRequireNameScheduleAndTask()
    {
        await using var fixture = new JanitorFixture(start: false);
        var schedule = new IntervalSchedule(JanitorFixture.DefaultInterval);
        Action task = () => { };

        fixture.Invoking(f => f.Janitor.Schedule(b => b.WithSchedule(schedule).WithScheduledTask(task)))
            .Should().Throw<InvalidOperationException>().WithMessage("*name*");
        fixture.Invoking(f => f.Janitor.Schedule(b => b.WithName(TaskName).WithScheduledTask(task)))
            .Should().Throw<InvalidOperationException>().WithMessage("*must have a schedule. Call WithSchedule, WithCronSchedule, WithIntervalSchedule or WithRunOnceSchedule*");
        fixture.Invoking(f => f.Janitor.Schedule(b => b.WithName(TaskName).WithSchedule(schedule)))
            .Should().Throw<InvalidOperationException>().WithMessage("*WithScheduledTask*");
        fixture.Invoking(f => f.Janitor.Schedule(b => b.WithName(" "))).Should().Throw<ArgumentException>();
        fixture.Invoking(f => f.Janitor.Schedule(b => b.WithSchedule(null!))).Should().Throw<ArgumentNullException>();
        fixture.Janitor.Should().BeEmpty();
    }

    [Fact]
    public async Task ShouldInjectServiceScopeAndScopedServices()
    {
        await using var fixture = new JanitorFixture(start: false);
        var resolvedFromScope = false;
        DisposableDependency? dependency = null;
        fixture.Schedule(TaskName, (IServiceScope scope, DisposableDependency disposableDependency, IServiceProvider serviceProvider) =>
        {
            dependency = disposableDependency;
            resolvedFromScope = ReferenceEquals(scope.ServiceProvider.GetRequiredService<DisposableDependency>(), disposableDependency)
                && ReferenceEquals(serviceProvider.GetRequiredService<DisposableDependency>(), disposableDependency);
        });

        await fixture.Janitor.Run(TaskName);

        resolvedFromScope.Should().BeTrue();
        dependency!.IsDisposed.Should().BeTrue("the scope is disposed when the execution has completed");
    }

    [Fact]
    public async Task ShouldNotFlowExecutionContextOfCallerIntoTask()
    {
        await using var fixture = new JanitorFixture(start: false);
        var asyncLocal = new AsyncLocal<string>();
        string? valueSeenByTask = "not invoked";
        fixture.Schedule(TaskName, () => { valueSeenByTask = asyncLocal.Value; });

        asyncLocal.Value = "Set by the caller";
        await fixture.Janitor.Run(TaskName);

        valueSeenByTask.Should().BeNull();
    }

    [Fact]
    public async Task ShouldInvokeStateHandlerWithNameStateAndException()
    {
        await using var fixture = new JanitorFixture();
        var invocations = new ConcurrentQueue<(string Name, TaskState State, Exception? Exception)>();
        fixture.Schedule(
            TaskName,
            (CancellationToken cancellationToken) => Task.FromException(new Exception("Failed")),
            stateHandler: (string name, TaskState state, Exception? exception) => invocations.Enqueue((name, state, exception)));

        await fixture.AdvanceToNextOccurrence(TaskName);
        await fixture.GetTask(TaskName).UntilState(TaskState.Failed);

        await Wait.Until(() => invocations.Any(i => i.State == TaskState.Failed), "the state handler to see the failure");
        var failure = invocations.Single(i => i.State == TaskState.Failed);
        failure.Name.Should().Be(TaskName);
        failure.Exception!.Message.Should().Be("Failed");
        invocations.Where(i => i.State != TaskState.Failed).Should().OnlyContain(i => i.Exception == null);
        fixture.Logs.Messages.Should().Contain("Failed to execute background task 'TestTask'");
    }

    [Fact]
    public async Task ShouldKeepSchedulingTaskAfterFailure()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () =>
        {
            _counter.Increment();
            throw new Exception("Failed");
        });

        await fixture.AdvanceToNextOccurrence(TaskName);
        await fixture.GetTask(TaskName).UntilState(TaskState.Failed);
        await fixture.AdvanceToNextOccurrence(TaskName);

        await _counter.WaitFor(2);
    }

    [Fact]
    public async Task ShouldLogFailingStateHandlerAndKeepRunning()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment(), stateHandler: () => Task.FromException(new Exception("Handler failed")));

        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(1);

        await Wait.Until(() => fixture.Logs.Messages.Contains("Failed to invoke state handler for task 'TestTask'"), "the handler failure to be logged");
    }

    [Fact]
    public async Task ShouldGiveStateHandlerServiceScopeAndLiveScopedServices()
    {
        await using var fixture = new JanitorFixture(start: false);
        var disposedWhenInvoked = new ConcurrentQueue<bool>();
        var resolvedFromScope = new ConcurrentQueue<bool>();
        fixture.Schedule(TaskName, () => { }, stateHandler: (IServiceScope scope, DisposableDependency dependency) =>
        {
            disposedWhenInvoked.Enqueue(dependency.IsDisposed);
            resolvedFromScope.Enqueue(ReferenceEquals(scope.ServiceProvider.GetRequiredService<DisposableDependency>(), dependency));
        });

        await fixture.Janitor.Run(TaskName);

        disposedWhenInvoked.Should().NotBeEmpty().And.OnlyContain(isDisposed => !isDisposed);
        resolvedFromScope.Should().NotBeEmpty().And.OnlyContain(isSameInstance => isSameInstance);
    }

    [Fact]
    public async Task ShouldReportStatesInOrderWhenStoppingAndStarting()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment(), stateHandler: _recorder.Handler);
        var task = fixture.GetTask(TaskName);

        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(1);
        await task.UntilState(TaskState.Scheduled);
        await fixture.Janitor.Stop(TaskName);
        await fixture.Janitor.Start(TaskName);

        _recorder.States.Should().Equal(
            TaskState.ScheduleRequested,
            TaskState.Scheduled,
            TaskState.Running,
            TaskState.Scheduled,
            TaskState.StopRequested,
            TaskState.Stopped,
            TaskState.ScheduleRequested,
            TaskState.Scheduled);
    }

    [Fact]
    public async Task ShouldPauseAndResumeTask()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment());
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(1);

        await fixture.Janitor.Pause(TaskName);
        await task.UntilState(TaskState.Paused);
        var skipped = await fixture.AdvanceToNextOccurrence(TaskName);
        await Wait.Until(() => task.NextOccurrence > skipped, "the paused occurrence to be skipped");
        _counter.Count.Should().Be(1);
        fixture.Logs.Messages.Should().Contain(m => m.StartsWith("Skipping the occurrence"));

        await fixture.Janitor.Resume(TaskName);
        task.State.Should().Be(TaskState.Scheduled);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(2);
    }

    [Fact]
    public async Task ShouldPauseTaskAfterCurrentExecutionWhenPausedWhileRunning()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        await fixture.Janitor.Pause(TaskName);
        task.State.Should().Be(TaskState.Running);
        _gate.SetResult();

        await task.UntilState(TaskState.Paused);
        var skipped = await fixture.AdvanceToNextOccurrence(TaskName);
        await Wait.Until(() => task.NextOccurrence > skipped, "the paused occurrence to be skipped");
        _counter.Count.Should().Be(1);
    }

    [Fact]
    public async Task ShouldWaitForExecutionToCompleteWhenStoppingTaskThatIgnoresCancellation()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        var stop = fixture.Janitor.Stop(TaskName);
        await task.UntilState(TaskState.StopRequested);
        stop.IsCompleted.Should().BeFalse();
        _gate.SetResult();
        await stop.WaitAsync(JanitorFixture.Timeout);

        task.State.Should().Be(TaskState.Stopped);
        task.NextOccurrence.Should().BeNull();

        await fixture.Janitor.Start(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(2);
    }

    [Fact]
    public async Task ShouldRestartTaskWhenStartedWhileStopping()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, WaitForCancellationTask);
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        var stop = fixture.Janitor.Stop(TaskName);
        var start = fixture.Janitor.Start(TaskName);
        await Task.WhenAll(stop, start).WaitAsync(JanitorFixture.Timeout);

        task.State.Should().Be(TaskState.Scheduled);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(2);
    }

    [Fact]
    public async Task ShouldDeleteTask()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => { }, stateHandler: _recorder.Handler);
        var task = fixture.GetTask(TaskName);
        await task.UntilState(TaskState.Scheduled);

        await fixture.Janitor.Delete(TaskName);

        fixture.Janitor.Should().BeEmpty();
        task.State.Should().Be(TaskState.Deleted);
        _recorder.States.Should().EndWith([TaskState.DeleteRequested, TaskState.Deleted]);
    }

    [Fact]
    public async Task ShouldWaitForExecutionToCompleteWhenDeletingTaskThatIgnoresCancellation()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        var delete = fixture.Janitor.Delete(TaskName);
        await task.UntilState(TaskState.DeleteRequested);
        delete.IsCompleted.Should().BeFalse();
        fixture.Janitor.Should().ContainSingle();
        _gate.SetResult();
        await delete.WaitAsync(JanitorFixture.Timeout);

        fixture.Janitor.Should().BeEmpty();
        task.State.Should().Be(TaskState.Deleted);
    }

    [Fact]
    public async Task ShouldManageTaskWhileJanitorIsNotRunning()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Schedule(TaskName, () => { });
        var task = fixture.GetTask(TaskName);
        task.State.Should().Be(TaskState.ScheduleRequested);

        await fixture.Janitor.Stop(TaskName);
        task.State.Should().Be(TaskState.Stopped);
        await fixture.Janitor.Pause(TaskName);
        task.State.Should().Be(TaskState.Stopped, "pausing a stopped task only takes effect when it starts");
        await fixture.Janitor.Start(TaskName);
        task.State.Should().Be(TaskState.ScheduleRequested);

        fixture.StartJanitor();
        await task.UntilState(TaskState.Paused);

        await fixture.Janitor.Delete(TaskName);
        fixture.Janitor.Should().BeEmpty();
    }

    [Fact]
    public async Task ShouldReportFailureAndStopTaskWhenScheduleThrows()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment(), new ThrowingSchedule(), _recorder.Handler);

        await fixture.GetTask(TaskName).UntilState(TaskState.Stopped);
        await _recorder.WaitForCount(5);

        _recorder.States.Should().Equal(TaskState.ScheduleRequested, TaskState.Scheduled, TaskState.Failed, TaskState.StopRequested, TaskState.Stopped);
        _recorder.Entries.Single(e => e.State == TaskState.Failed).Exception.Should().BeOfType<InvalidOperationException>();
        fixture.Logs.Messages.Should().Contain("Failed to get the next occurrence for task 'TestTask'. The task has been stopped.");

        // The janitor keeps running other tasks.
        fixture.Schedule("Other", () => _counter.Increment());
        await fixture.AdvanceToNextOccurrence("Other");
        await _counter.WaitFor(1);
    }

    [Fact]
    public async Task ShouldExecuteRunOnceTaskOnceAndDeleteIt()
    {
        await using var fixture = new JanitorFixture();
        var due = JanitorFixture.StartTime.UtcDateTime.AddMinutes(1);
        fixture.Schedule(TaskName, () => _counter.Increment(), new RunOnceSchedule(due), _recorder.Handler);

        // The clock is moved to exactly the due time and doesn't move while the task executes.
        // Asking the schedule for the next occurrence at that time returns the same occurrence again.
        (await fixture.AdvanceToNextOccurrence(TaskName)).Should().Be(due);

        await Wait.Until(() => !fixture.Janitor.Any(), "the task to be deleted");
        await _recorder.WaitForCount(6);
        _counter.Count.Should().Be(1);
        _recorder.States.Should().Equal(
            TaskState.ScheduleRequested,
            TaskState.Scheduled,
            TaskState.Running,
            TaskState.Scheduled,
            TaskState.DeleteRequested,
            TaskState.Deleted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    public async Task ShouldDeleteTaskWithoutExecutingItWhenThereIsNoFutureOccurrence(int? secondsFromNow)
    {
        await using var fixture = new JanitorFixture();
        DateTime? next = secondsFromNow is null ? null : JanitorFixture.StartTime.UtcDateTime.AddSeconds(secondsFromNow.Value);
        fixture.Schedule(TaskName, () => _counter.Increment(), new FixedSchedule(next));

        await Wait.Until(() => !fixture.Janitor.Any(), "the task to be deleted");

        _counter.Count.Should().Be(0);
    }

    [Fact]
    public async Task ShouldNotExecuteRunOnceTaskWithPassedDate()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment(), new RunOnceSchedule(JanitorFixture.StartTime.UtcDateTime.AddMilliseconds(-50)));

        await Wait.Until(() => !fixture.Janitor.Any(), "the task to be deleted");

        _counter.Count.Should().Be(0);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public async Task ShouldTreatOccurrencesAsUtc(DateTimeKind kind)
    {
        await using var fixture = new JanitorFixture();
        var kindsPassedToSchedule = new ConcurrentQueue<DateTimeKind>();
        var dueUtc = JanitorFixture.StartTime.UtcDateTime.AddMinutes(1);
        var occurrence = kind == DateTimeKind.Local ? dueUtc.ToLocalTime() : DateTime.SpecifyKind(dueUtc, DateTimeKind.Unspecified);
        var schedule = new DelegateSchedule(utcNow =>
        {
            kindsPassedToSchedule.Enqueue(utcNow.Kind);
            return kindsPassedToSchedule.Count == 1 ? occurrence : null;
        });
        fixture.Schedule(TaskName, () => _counter.Increment(), schedule);

        var due = await fixture.AdvanceToNextOccurrence(TaskName);

        due.Should().Be(dueUtc);
        due.Kind.Should().Be(DateTimeKind.Utc);

        await Wait.Until(() => !fixture.Janitor.Any(), "the task to be deleted");
        _counter.Count.Should().Be(1);
        kindsPassedToSchedule.Should().HaveCount(2).And.OnlyContain(kind => kind == DateTimeKind.Utc);
    }

    [Fact]
    public async Task ShouldExecuteTaskScheduledFarInTheFuture()
    {
        await using var fixture = new JanitorFixture();
        var due = JanitorFixture.StartTime.UtcDateTime.AddYears(1);
        fixture.Schedule(TaskName, () => _counter.Increment(), new RunOnceSchedule(due));
        await Wait.Until(() => fixture.GetTask(TaskName).NextOccurrence == due, "the task to be scheduled");

        // Long waits are split up, so the clock is checked again along the way.
        fixture.Time.SetUtcNow(due.AddMinutes(-1));
        await Task.Delay(100);
        _counter.Count.Should().Be(0);

        fixture.Time.SetUtcNow(due);
        await _counter.WaitFor(1);
    }

    [Fact]
    public async Task ShouldStopTasksAndWaitForThemWhenJanitorStops()
    {
        await using var fixture = new JanitorFixture();
        var cleanedUp = false;
        fixture.Schedule(
            TaskName,
            async (CancellationToken cancellationToken) =>
            {
                _started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                finally
                {
                    await Task.Yield();
                    cleanedUp = true;
                }
            },
            stateHandler: _recorder.Handler);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        await fixture.StopJanitor();

        cleanedUp.Should().BeTrue();
        fixture.GetTask(TaskName).State.Should().Be(TaskState.Stopped);
        _recorder.States.Should().EndWith([TaskState.StopRequested, TaskState.Stopped]);
    }

    [Fact]
    public async Task ShouldScheduleTasksAfterJanitorHasStoppedAndRunThemWhenStartedAgain()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule("Existing", () => { });
        await fixture.GetTask("Existing").UntilState(TaskState.Scheduled);
        await fixture.StopJanitor();
        fixture.GetTask("Existing").State.Should().Be(TaskState.Stopped);

        fixture.Schedule(TaskName, () => _counter.Increment());
        fixture.GetTask(TaskName).State.Should().Be(TaskState.ScheduleRequested);

        fixture.StartJanitor();
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(1);
        await fixture.GetTask("Existing").UntilState(TaskState.Scheduled);
    }

    [Fact]
    public async Task ShouldNotStartJanitorTwice()
    {
        await using var fixture = new JanitorFixture();

        Func<Task> startAgain = () => fixture.Janitor.Start(CancellationToken.None);

        await startAgain.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ShouldHandleConcurrentScheduling()
    {
        await using var fixture = new JanitorFixture();

        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() => fixture.Schedule($"Task{i}", () => { }))));

        fixture.Janitor.Should().HaveCount(100);
        await Wait.Until(() => fixture.Janitor.All(task => task.State == TaskState.Scheduled), "all tasks to be scheduled");
    }

    [Fact]
    public async Task ShouldStayConsistentWhenOperationsAreCalledConcurrently()
    {
        await using var fixture = new JanitorFixture(useFakeTime: false);
        fixture.Schedule(TaskName, async () => { await Task.Yield(); _counter.Increment(); }, new IntervalSchedule(TimeSpan.FromMilliseconds(1)));
        Func<string, Task>[] operations = [fixture.Janitor.Pause, fixture.Janitor.Resume, fixture.Janitor.Stop, fixture.Janitor.Start, fixture.Janitor.Run];

        await Task.WhenAll(Enumerable.Range(0, 1000).Select(i => Task.Run(async () =>
        {
            try
            {
                await operations[i % operations.Length](TaskName);
            }
            catch (OperationCanceledException)
            {
                // A manual run that was cancelled by a concurrent stop.
            }
        }))).WaitAsync(JanitorFixture.Timeout);

        await fixture.Janitor.Start(TaskName);
        await fixture.Janitor.Resume(TaskName);
        var count = _counter.Count;
        await _counter.WaitFor(count + 3);
        fixture.GetTask(TaskName).State.Should().BeOneOf(TaskState.Scheduled, TaskState.Running);
    }

    [Fact]
    public async Task ShouldReplaceAndDeleteTaskWithSameName()
    {
        await using var fixture = new JanitorFixture();
        var replacedCounter = new Counter();
        fixture.Schedule(TaskName, () => replacedCounter.Increment());
        var replaced = fixture.GetTask(TaskName);
        await replaced.UntilState(TaskState.Scheduled);

        fixture.Schedule(TaskName, () => _counter.Increment());

        await replaced.UntilState(TaskState.Deleted);
        fixture.Janitor.Should().ContainSingle().Which.Should().NotBeSameAs(replaced);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(1);
        replacedCounter.Count.Should().Be(0);
    }

    [Fact]
    public async Task ShouldReportFailureWhenTaskThrowsOperationCanceledExceptionOfItsOwn()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(
            TaskName,
            async (CancellationToken cancellationToken) =>
            {
                await Task.Yield();
                throw new TaskCanceledException("The request timed out");
            },
            stateHandler: _recorder.Handler);

        await fixture.AdvanceToNextOccurrence(TaskName);
        await fixture.GetTask(TaskName).UntilState(TaskState.Failed);

        await Wait.Until(() => _recorder.States.Contains(TaskState.Failed), "the state handler to see the failure");
        _recorder.Entries.Single(e => e.State == TaskState.Failed).Exception.Should().BeOfType<TaskCanceledException>();
        fixture.Logs.Messages.Should().Contain("Failed to execute background task 'TestTask'");
    }

    [Fact]
    public async Task ShouldRunTaskWhenJanitorIsNotRunning()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Schedule(TaskName, (SampleDependency sampleDependency, CancellationToken cancellationToken) => _counter.Increment());

        await fixture.Janitor.Run(TaskName);

        _counter.Count.Should().Be(1);
        fixture.GetTask(TaskName).State.Should().Be(TaskState.ScheduleRequested);
    }

    [Fact]
    public async Task ShouldNotResumePausedTaskWhenRunningItManually()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment());
        await fixture.GetTask(TaskName).UntilState(TaskState.Scheduled);
        await fixture.Janitor.Pause(TaskName);

        await fixture.Janitor.Run(TaskName);

        _counter.Count.Should().Be(1);
        fixture.GetTask(TaskName).State.Should().Be(TaskState.Paused);
    }

    [Fact]
    public async Task ShouldRethrowExceptionFromManualRun()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, (CancellationToken cancellationToken) => Task.FromException(new InvalidOperationException("Boom")));

        Func<Task> run = () => fixture.Janitor.Run(TaskName);

        await run.Should().ThrowAsync<InvalidOperationException>().WithMessage("Boom");
        fixture.GetTask(TaskName).State.Should().Be(TaskState.Failed);
    }

    [Fact]
    public async Task ShouldNotOverlapManualRunWithScheduledExecution()
    {
        await using var fixture = new JanitorFixture();
        var executing = 0;
        var maxExecuting = 0;
        fixture.Schedule(TaskName, async () =>
        {
            var current = Interlocked.Increment(ref executing);
            InterlockedMax(ref maxExecuting, current);
            await BlockingTask();
            Interlocked.Decrement(ref executing);
        });
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        var run = fixture.Janitor.Run(TaskName);
        await Task.Delay(100);
        run.IsCompleted.Should().BeFalse();
        _counter.Count.Should().Be(1);
        _gate.SetResult();
        await run.WaitAsync(JanitorFixture.Timeout);

        _counter.Count.Should().Be(2);
        maxExecuting.Should().Be(1);
    }

    [Fact]
    public async Task ShouldCancelManualRunWhenTaskIsStopped()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, WaitForCancellationTask, new RunOnceSchedule(JanitorFixture.StartTime.UtcDateTime.AddDays(1)));
        var run = fixture.Janitor.Run(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        await fixture.Janitor.Stop(TaskName);

        await run.Awaiting(r => r).Should().ThrowAsync<OperationCanceledException>();
        fixture.GetTask(TaskName).State.Should().Be(TaskState.Stopped);
    }

    [Fact]
    public async Task ShouldAllowTaskToDeleteItself()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, async (IJanitor janitor) =>
        {
            _counter.Increment();
            await janitor.Delete(TaskName);
        });

        await fixture.AdvanceToNextOccurrence(TaskName);

        await Wait.Until(() => !fixture.Janitor.Any(), "the task to delete itself");
        _counter.Count.Should().Be(1);
    }

    [Fact]
    public async Task ShouldAllowStateHandlerToStopTask()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(
            TaskName,
            (CancellationToken cancellationToken) => Task.FromException(new Exception("Failed")),
            stateHandler: async (TaskState state, IJanitor janitor) =>
            {
                if (state == TaskState.Failed)
                {
                    await janitor.Stop(TaskName);
                }
            });

        await fixture.AdvanceToNextOccurrence(TaskName);

        await fixture.GetTask(TaskName).UntilState(TaskState.Stopped);
    }

    [Fact]
    public async Task ShouldThrowDescriptiveExceptionForUnknownTask()
    {
        await using var fixture = new JanitorFixture();

        Func<Task> pause = () => fixture.Janitor.Pause("Unknown");

        await pause.Should().ThrowAsync<KeyNotFoundException>().WithMessage("No task named 'Unknown' has been scheduled.");
    }

    [Fact]
    public async Task ShouldPreserveExistingTasksWhenAddingNewTask()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule("1", () => { });
        fixture.Schedule("2", () => { });
        await Wait.Until(() => fixture.Janitor.All(task => task.State == TaskState.Scheduled), "both tasks to be scheduled");
        await fixture.Janitor.Pause("1");

        fixture.Schedule("3", () => { });

        await fixture.GetTask("3").UntilState(TaskState.Scheduled);
        fixture.GetTask("1").State.Should().Be(TaskState.Paused);
        fixture.GetTask("2").State.Should().Be(TaskState.Scheduled);
    }

    [Fact]
    public async Task ShouldChainSchedulingAndEnumerateTasks()
    {
        await using var fixture = new JanitorFixture();
        var schedule = new IntervalSchedule(JanitorFixture.DefaultInterval);

        fixture.Janitor
            .Schedule(builder => builder.WithName("First").WithSchedule(schedule).WithScheduledTask(() => { }))
            .Schedule(builder => builder.WithName("Second").WithSchedule(schedule).WithScheduledTask(() => { }));

        fixture.Janitor.Select(task => task.Name).Should().BeEquivalentTo("First", "Second");
        var tasks = new List<object>();
        foreach (var task in (IEnumerable)fixture.Janitor)
        {
            tasks.Add(task);
        }

        tasks.Should().HaveCount(2);
    }

    [Fact]
    public async Task ShouldExecuteTasksUsingSystemClock()
    {
        await using var fixture = new JanitorFixture(useFakeTime: false);

        fixture.Schedule(TaskName, () => _counter.Increment(), new IntervalSchedule(TimeSpan.FromMilliseconds(20)));

        await _counter.WaitFor(3);
    }

    [Fact]
    public async Task ShouldReturnImmediatelyWhenJanitorIsStartedWithCancelledToken()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Schedule(TaskName, () => { });
        var task = fixture.GetTask(TaskName);

        await fixture.Janitor.Start(new CancellationToken(canceled: true)).WaitAsync(JanitorFixture.Timeout);

        task.State.Should().Be(TaskState.ScheduleRequested);
        fixture.StartJanitor();
        await task.UntilState(TaskState.Scheduled);
    }

    [Fact]
    public async Task ShouldIgnoreStartOfTaskThatIsAlreadyStarted()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Schedule(TaskName, () => { }, stateHandler: _recorder.Handler);
        var task = fixture.GetTask(TaskName);

        await fixture.Janitor.Start(TaskName);
        task.State.Should().Be(TaskState.ScheduleRequested);

        fixture.StartJanitor();
        await task.UntilState(TaskState.Scheduled);
        await fixture.Janitor.Start(TaskName);

        task.State.Should().Be(TaskState.Scheduled);
        _recorder.States.Should().Equal(TaskState.ScheduleRequested, TaskState.Scheduled);
    }

    [Fact]
    public async Task ShouldNotStartTaskThatWasStoppedBeforeJanitorStarted()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Schedule(TaskName, () => { }, stateHandler: _recorder.Handler);
        var task = fixture.GetTask(TaskName);
        await fixture.Janitor.Stop(TaskName);

        fixture.StartJanitor();
        await fixture.Janitor.Resume(TaskName); // Handled after the janitor has told the task that it has started.

        task.State.Should().Be(TaskState.Stopped);
        task.NextOccurrence.Should().BeNull();
        _recorder.States.Should().Equal(TaskState.ScheduleRequested, TaskState.StopRequested, TaskState.Stopped);
    }

    [Fact]
    public async Task ShouldScheduleTaskWhenExecutionContextFlowIsSuppressed()
    {
        await using var fixture = new JanitorFixture(start: false);
        using (ExecutionContext.SuppressFlow())
        {
            fixture.Schedule(TaskName, () => _counter.Increment());
        }

        await fixture.Janitor.Run(TaskName);

        _counter.Count.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouldHandleOccurrenceThatIsDueDuringManualRun(bool pauseBeforeRunCompletes)
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await task.UntilState(TaskState.Scheduled);
        var run = fixture.Janitor.Run(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        await fixture.AdvanceToNextOccurrence(TaskName);
        await fixture.Logs.WaitForMessage("is due while the task is executing");
        if (pauseBeforeRunCompletes)
        {
            await fixture.Janitor.Pause(TaskName);
        }

        _gate.SetResult();
        await run.WaitAsync(JanitorFixture.Timeout);

        if (pauseBeforeRunCompletes)
        {
            // Skipped, just like an occurrence that is due while the task is paused.
            await fixture.Logs.WaitForMessage("Skipping the occurrence");
            _counter.Count.Should().Be(1);
            task.State.Should().Be(TaskState.Paused);
        }
        else
        {
            // Executed as soon as the manual run has completed.
            await _counter.WaitFor(2);
        }
    }

    [Fact]
    public async Task ShouldRejectStartAndRunWhileTaskIsBeingDeleted()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);
        var queuedRun = fixture.Janitor.Run(TaskName);
        var delete = fixture.Janitor.Delete(TaskName);
        await task.UntilState(TaskState.DeleteRequested);

        await fixture.Awaiting(f => f.Janitor.Start(TaskName)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*being deleted*");
        await fixture.Awaiting(f => f.Janitor.Run(TaskName)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*being deleted*");
        var secondDelete = fixture.Janitor.Delete(TaskName);
        await fixture.Janitor.Pause(TaskName); // Handled after the second delete.
        delete.IsCompleted.Should().BeFalse();
        secondDelete.IsCompleted.Should().BeFalse();
        _gate.SetResult();

        await Task.WhenAll(delete, secondDelete).WaitAsync(JanitorFixture.Timeout);
        await queuedRun.Awaiting(r => r).Should().ThrowAsync<InvalidOperationException>().WithMessage("*has been deleted*");
        task.State.Should().Be(TaskState.Deleted);
        _counter.Count.Should().Be(1);
    }

    [Fact]
    public async Task ShouldAnswerCommandsThatWereQueuedBeforeTaskWasDeleted()
    {
        var blockingLogger = new BlockingLoggerProvider(message => message.Contains("to 'DeleteRequested'"));
        await using var fixture = new JanitorFixture(configureServices: JanitorFixture.WithLoggerProvider(blockingLogger));
        fixture.Schedule(TaskName, () => _counter.Increment());
        await fixture.GetTask(TaskName).UntilState(TaskState.Scheduled);

        var delete = fixture.Janitor.Delete(TaskName);
        await blockingLogger.Blocked.Task.WaitAsync(JanitorFixture.Timeout);
        var run = fixture.Janitor.Run(TaskName);
        var stop = fixture.Janitor.Stop(TaskName);
        blockingLogger.Release();

        await Task.WhenAll(delete, stop).WaitAsync(JanitorFixture.Timeout);
        await run.Awaiting(r => r).Should().ThrowAsync<InvalidOperationException>().WithMessage("*has been deleted*");
        _counter.Count.Should().Be(0);
    }

    [Fact]
    public async Task ShouldAnswerCommandsSentAfterTaskWasDeleted()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => _counter.Increment());
        var task = fixture.GetTask(TaskName);
        await fixture.Janitor.Delete(TaskName);

        // The janitor can hold on to a task that is deleted at the same time, when it is stopping for instance.
        await task.ShutdownAsync().WaitAsync(JanitorFixture.Timeout);
        await task.StopAsync().WaitAsync(JanitorFixture.Timeout);
        await task.Awaiting(t => t.RunAsync()).Should().ThrowAsync<InvalidOperationException>().WithMessage("*has been deleted*");
        _counter.Count.Should().Be(0);
    }

    [Fact]
    public async Task ShouldWaitForPendingStopWhenJanitorStops()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await fixture.AdvanceToNextOccurrence(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);
        var stop = fixture.Janitor.Stop(TaskName);
        await task.UntilState(TaskState.StopRequested);

        var janitorStopped = fixture.StopJanitor();
        await fixture.Logs.WaitForMessage("Janitor is stopping");
        await fixture.Janitor.Resume(TaskName); // Handled after the shutdown, which is sent before the log entry is written.
        janitorStopped.IsCompleted.Should().BeFalse();
        stop.IsCompleted.Should().BeFalse();
        _gate.SetResult();

        await janitorStopped;
        await stop.WaitAsync(JanitorFixture.Timeout);
        task.State.Should().Be(TaskState.Stopped);
    }

    [Fact]
    public async Task ShouldIgnoreOccurrenceThatBecomesDueWhileTaskIsBeingStopped()
    {
        var blockingLogger = new BlockingLoggerProvider(message => message.Contains("to 'Paused'"));
        await using var fixture = new JanitorFixture(configureServices: JanitorFixture.WithLoggerProvider(blockingLogger));
        fixture.Schedule(TaskName, () => _counter.Increment());
        var task = fixture.GetTask(TaskName);
        await Wait.Until(() => task.NextOccurrence is not null, "the task to be scheduled");

        // Hold up the command loop while a stop is queued, and then the occurrence. FakeTimeProvider invokes
        // timers synchronously, so the occurrence has been queued when SetUtcNow returns.
        var pause = fixture.Janitor.Pause(TaskName);
        await blockingLogger.Blocked.Task.WaitAsync(JanitorFixture.Timeout);
        var stop = fixture.Janitor.Stop(TaskName);
        fixture.Time.SetUtcNow(task.NextOccurrence!.Value);
        blockingLogger.Release();
        await Task.WhenAll(pause, stop).WaitAsync(JanitorFixture.Timeout);
        await fixture.Janitor.Resume(TaskName); // Handled after the occurrence.

        _counter.Count.Should().Be(0);
        task.State.Should().Be(TaskState.Stopped);
        task.NextOccurrence.Should().BeNull();
        fixture.Logs.Messages.Should().NotContain(message => message.Contains("Skipping"));
    }

    [Fact]
    public async Task ShouldStopTaskThatIsAlreadyStopped()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => { }, stateHandler: _recorder.Handler);
        var task = fixture.GetTask(TaskName);
        await task.UntilState(TaskState.Scheduled);
        await fixture.Janitor.Stop(TaskName);

        await fixture.Janitor.Stop(TaskName);

        task.State.Should().Be(TaskState.Stopped);
        _recorder.States.Should().Equal(TaskState.ScheduleRequested, TaskState.Scheduled, TaskState.StopRequested, TaskState.Stopped);
    }

    [Fact]
    public async Task ShouldStartStoppedTaskWhileItIsRunManually()
    {
        await using var fixture = new JanitorFixture(start: false);
        fixture.Schedule(TaskName, BlockingTask);
        var task = fixture.GetTask(TaskName);
        await fixture.Janitor.Stop(TaskName);
        var run = fixture.Janitor.Run(TaskName);
        await _started.Task.WaitAsync(JanitorFixture.Timeout);

        await fixture.Janitor.Start(TaskName);
        task.State.Should().Be(TaskState.Running);
        _gate.SetResult();
        await run.WaitAsync(JanitorFixture.Timeout);

        task.State.Should().Be(TaskState.ScheduleRequested, "the task follows its schedule when the janitor starts");
        fixture.StartJanitor();
        await task.UntilState(TaskState.Scheduled);
    }

    [Fact]
    public async Task ShouldLogFailureOfOperationRequestedFromInsideTask()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, async (IJanitor janitor) =>
        {
            await janitor.Delete(TaskName);
            await janitor.Run(TaskName);
        });

        await fixture.AdvanceToNextOccurrence(TaskName);

        await fixture.Logs.WaitForMessage("The 'Run' operation for task 'TestTask' was requested from inside a scheduled task or state handler and failed.");
        var entry = fixture.Logs.Entries.Single(entry => entry.Message.Contains("'Run' operation"));
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("being deleted");
        await Wait.Until(() => !fixture.Janitor.Any(), "the task to delete itself");
    }

    [Fact]
    public async Task ShouldKeepWorkingWhenLoggingProviderThrows()
    {
        await using var fixture = new JanitorFixture(configureServices: JanitorFixture.WithLoggerProvider(new ThrowingLoggerProvider()));
        fixture.Schedule(TaskName, () => _counter.Increment());
        var task = fixture.GetTask(TaskName);

        await fixture.AdvanceToNextOccurrence(TaskName);
        await _counter.WaitFor(1);
        await fixture.Janitor.Stop(TaskName);
        await fixture.Janitor.Start(TaskName);
        await task.UntilState(TaskState.Scheduled);
        await fixture.Janitor.Delete(TaskName);

        fixture.Janitor.Should().BeEmpty();
        task.State.Should().Be(TaskState.Deleted);
    }

    [Fact]
    public async Task ShouldFailExecutionWhenTaskReturnsNull()
    {
        await using var fixture = new JanitorFixture();
        fixture.Schedule(TaskName, () => (Task)null!);

        await fixture.Awaiting(f => f.Janitor.Run(TaskName)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*returned null*");

        fixture.GetTask(TaskName).State.Should().Be(TaskState.Failed);
    }

    [Fact]
    public async Task ShouldNotRepeatOccurrenceWhenClockIsTurnedBack()
    {
        var clock = new AdjustableTimeProvider(new FakeTimeProvider(JanitorFixture.StartTime));
        await using var fixture = new JanitorFixture(useFakeTime: false, configureServices: services => services.AddSingleton<TimeProvider>(clock));
        var everyWholeMinute = new DelegateSchedule(utcNow => new DateTime(utcNow.Ticks - (utcNow.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Utc).AddMinutes(1));
        fixture.Schedule(TaskName, () =>
        {
            _counter.Increment();
            clock.Offset = TimeSpan.FromSeconds(-30);
        }, everyWholeMinute);
        var task = fixture.GetTask(TaskName);
        await Wait.Until(() => task.NextOccurrence is not null, "the task to be scheduled");

        clock.Time.SetUtcNow(task.NextOccurrence!.Value);
        await _counter.WaitFor(1);

        // The schedule is asked for the occurrence after the one that executed, not after the current (earlier) time,
        // which would give the occurrence that just executed.
        var expected = JanitorFixture.StartTime.UtcDateTime.AddMinutes(2);
        await Wait.Until(() => task.NextOccurrence == expected, $"the next occurrence to be {expected} (it is {task.NextOccurrence})");
        task.State.Should().Be(TaskState.Scheduled);
        _counter.Count.Should().Be(1);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var previous = Interlocked.CompareExchange(ref target, value, current);
            if (previous == current)
            {
                return;
            }

            current = previous;
        }
    }
}
