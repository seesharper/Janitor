# Janitor

A dead simple background task scheduler for .NET.

## What is it?

Janitor runs code in the background according to a schedule: once at a given time, at a fixed interval, or following a cron expression. There is no database, no persistence and no dashboard. It is just a task scheduler.

## Why?

Established frameworks such as [Quartz.NET](https://www.quartz-scheduler.net/) and [Hangfire](https://www.hangfire.io/) are great, but sometimes all we need is to run some code every now and then without bringing along a lot of baggage. Janitor only depends on the `Microsoft.Extensions` abstractions for dependency injection, logging and hosting.

## Installation

```shell
dotnet add package Janitor
```

Janitor targets .NET 10.

## Getting started

Say that we have a method that sends emails to our valued customers:

```csharp
public async Task SendEmailToValuedCustomers(CancellationToken cancellationToken)
{
    // Code that sends emails here...
}
```

The following code schedules the method to be executed once, 60 seconds from now:

```csharp
janitor.Schedule(builder => builder
    .WithName("SendEmails")
    .WithRunOnceSchedule(DateTime.UtcNow.AddSeconds(60))
    .WithScheduledTask((CancellationToken cancellationToken) => SendEmailToValuedCustomers(cancellationToken)));
```

Tasks are executed once the janitor has been started, which is typically done by a hosted service. See [Hosting](#hosting) for a complete example.

## Schedules

A schedule decides when a task is executed. Janitor comes with three schedules, and the builder has a method for each of them:

| Builder method | Schedule | Executes the task |
| --- | --- | --- |
| `WithCronSchedule("0 14 * * 1")` | `CronSchedule` | According to a cron expression |
| `WithIntervalSchedule(TimeSpan.FromMinutes(5))` | `IntervalSchedule` | At a fixed interval |
| `WithRunOnceSchedule(DateTime.UtcNow.AddHours(1))` | `RunOnceSchedule` | Once, at the given point in time |

Any other schedule can be used by implementing `ISchedule` and passing it to `WithSchedule` (see [Custom schedules](#custom-schedules)). The janitor asks the schedule for the next point in time (UTC) at which the task should be executed:

```csharp
public interface ISchedule
{
    DateTime? GetNext(DateTime utcNow);
}
```

`GetNext` is called when the task starts and again after each execution, with the current time (UTC). As long as it returns a point in time in the future, the task stays scheduled. The task is deleted from the janitor when `GetNext` returns:

* `null`,
* a point in time that has already passed, or
* a point in time that isn't after the previous occurrence.

If `GetNext` throws an exception, the task changes to the `Failed` state and is then stopped.

Executions of a task never overlap. The next occurrence is calculated when the current execution has completed, so occurrences missed while a task was executing (or while the machine was asleep) are skipped rather than executed in a burst.

### Run once

`WithRunOnceSchedule` executes a task once at the given point in time and then deletes it. If the point in time has already passed when the task is scheduled, the task is deleted without being executed.

### Fixed interval

`WithIntervalSchedule` executes a task at a fixed interval. The first execution is one interval after the task starts, and after that the interval is measured from when the previous scheduled execution completed. Executing the task with `Run` doesn't affect the schedule: an occurrence that becomes due while `Run` is executing the task executes as soon as that execution has completed.

### Cron expressions

`WithCronSchedule` executes a task according to a cron expression. Expressions are parsed by the [Cronos](https://github.com/HangfireIO/Cronos) library. Both the standard format with five fields and a format with six fields, where the first field is seconds, are supported, as are macros such as `@daily`.

So if we wanted to execute `SendEmailToValuedCustomers` every Monday at 2 PM (UTC):

```csharp
janitor.Schedule(builder => builder
    .WithName("SendEmails")
    .WithCronSchedule("0 14 * * 1")
    .WithScheduledTask((CancellationToken cancellationToken) => SendEmailToValuedCustomers(cancellationToken)));
```

Expressions are evaluated in UTC unless you pass a time zone. In a time zone with daylight saving time, this executes at 2 PM local time all year:

```csharp
.WithCronSchedule("0 14 * * 1", TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo"))
```

An invalid expression throws a `FormatException` when the task is scheduled.

> [crontab guru](https://crontab.guru/) is handy for building cron expressions.

### Custom schedules

This schedule executes a task at each of the given points in time. After the last one, it returns `null`, which deletes the task:

```csharp
public class FixedTimesSchedule(params DateTime[] utcTimes) : ISchedule
{
    public DateTime? GetNext(DateTime utcNow)
        => utcTimes.Where(time => time > utcNow).Select(time => (DateTime?)time).Min();
}
```

Custom schedules are passed to `WithSchedule`:

```csharp
janitor.Schedule(builder => builder
    .WithName("Reminders")
    .WithSchedule(new FixedTimesSchedule(firstReminderUtc, secondReminderUtc))
    .WithScheduledTask((CancellationToken cancellationToken) => SendReminder(cancellationToken)));
```

## Task management

Tasks can be scheduled, stopped, started, paused, resumed, executed and deleted at any time, also while the janitor isn't running.

| Operation      | Description |
| -------------- | ----------- |
| `Schedule`     | Schedules a new task. A task that has the same name is deleted and replaced by the new task. |
| `Stop(name)`   | Stops a task. If the task is executing, its `CancellationToken` is cancelled. The task stays in the janitor and can be started again. |
| `Start(name)`  | Starts a stopped task. |
| `Pause(name)`  | Pauses a task. It keeps its schedule, but occurrences are skipped until it is resumed. An execution that is in progress runs to completion. |
| `Resume(name)` | Resumes a paused task. |
| `Delete(name)` | Deletes a task. If the task is executing, its `CancellationToken` is cancelled. |
| `Run(name)`    | Executes a task right away and waits for it to complete. Exceptions thrown by the task are rethrown. The schedule isn't affected. Useful for testing. |

The task returned by each operation completes when the operation has taken effect and the state handler has been invoked. For instance, `await janitor.Stop("SendEmails")` returns when the task has stopped, which means that an execution in progress has completed. Operations on a name that hasn't been scheduled throw a `KeyNotFoundException`.

> Pass the `CancellationToken` on to everything that is awaited inside a scheduled task. The janitor uses it to cancel the task when it is stopped or deleted, or when the janitor stops. A task that ignores the token keeps Stop, Delete and the shutdown of the janitor waiting until it completes.

Operations can also be called from inside a scheduled task or a state handler, for instance to let a task delete itself. To prevent deadlocks, these calls are queued and return right away without waiting for the operation to take effect.

The janitor is an `IEnumerable<ScheduledTask>`, which makes it easy to show the state of each task. `Schedule` is the schedule the task was created with:

```csharp
foreach (var task in janitor)
{
    var cron = task.Schedule is CronSchedule cronSchedule ? cronSchedule.Expression : "-";
    Console.WriteLine($"{task.Name} ({cron}): {task.State}, next occurrence: {task.NextOccurrence}");
}
```

### Categories

Tasks can be grouped in categories with `WithCategory`. A task that isn't given a category belongs to the `Default` category (`ScheduledTask.DefaultCategory`), so `Category` is never `null`:

```csharp
janitor.Schedule(builder => builder
    .WithName("SendEmails")
    .WithCategory("Notifications")
    .WithCronSchedule("0 14 * * 1")
    .WithScheduledTask((CancellationToken cancellationToken) => SendEmailToValuedCustomers(cancellationToken)));

foreach (var category in janitor.GroupBy(task => task.Category))
{
    Console.WriteLine($"{category.Key}: {string.Join(", ", category.Select(task => task.Name))}");
}
```

A category is only a label. Task names are unique across categories: operations take the name of a task, and scheduling a task with the name of an existing task replaces that task, also when it is in another category.

## Dependency injection

Janitor follows the same pattern as ASP.NET Core minimal APIs: dependencies are injected by declaring them as parameters of the delegate. Janitor creates a new container scope for each execution, and services are resolved from that scope. They must be registered in the `IServiceCollection`.

```csharp
janitor.Schedule(builder => builder
    .WithName("SendEmails")
    .WithCronSchedule("0 14 * * 1")
    .WithScheduledTask(async (IDbConnection dbConnection, CancellationToken cancellationToken) =>
    {
        // Use the connection here...
    }));
```

Besides registered services, a scheduled task can take the following parameters:

* `CancellationToken` - Cancelled when the task is stopped or deleted, or when the janitor stops.
* `IServiceScope` - The container scope that was created for the execution.
* `IServiceProvider` - The service provider of that scope.

The delegate can return `void`, `Task`, `Task<T>`, `ValueTask` or `ValueTask<T>`. `async void` delegates are rejected because they can't be awaited. The delegate is checked when the task is scheduled, and so are the name and schedule, which are required.

## Handling state changes

A state handler is invoked every time a task changes state. This is useful for applications that keep track of their tasks, for instance by storing the state in a database or reporting failures.

```csharp
janitor.Schedule(builder => builder
    .WithName("SendEmails")
    .WithCronSchedule("0 14 * * 1")
    .WithStateHandler(async (string name, TaskState state, Exception? exception, ITaskStatusStore statusStore) =>
    {
        await statusStore.Save(name, state, exception?.Message);
    })
    .WithScheduledTask((CancellationToken cancellationToken) => SendEmailToValuedCustomers(cancellationToken)));
```

A state handler can take the following parameters, in any order:

* `string` - The name of the task.
* `TaskState` - The new state.
* `Exception` - The exception that caused the `Failed` state, otherwise `null`.
* `IServiceScope` - The container scope that was created for the invocation.
* Any service registered in the container, resolved from that scope.

The handlers of a task are invoked one at a time, in the order the state changes happen. Exceptions thrown by a state handler are logged and otherwise ignored.

These are the states a task can be in:

| State               | Description |
| ------------------- | ----------- |
| `ScheduleRequested` | The task has been scheduled or started, and will follow its schedule when the janitor is running. |
| `Scheduled`         | The task is waiting for its next occurrence. |
| `Running`           | The task is executing. |
| `Paused`            | The task is paused. Occurrences are skipped until it is resumed. |
| `Failed`            | The most recent execution threw an exception. The task keeps its schedule and stays in this state until it executes again. |
| `StopRequested`     | The task has been asked to stop, and is waiting for its execution to complete. |
| `Stopped`           | The task has stopped. It can be started again. |
| `DeleteRequested`   | The task has been asked to be deleted, and is waiting for its execution to complete. |
| `Deleted`           | The task has been removed from the janitor. |

A few typical sequences:

* A recurring task: `ScheduleRequested` → `Scheduled` → `Running` → `Scheduled` → `Running` → ...
* A failing execution: ... → `Running` → `Failed` → `Running` → `Scheduled` → ...
* A task that is stopped and started again: ... → `StopRequested` → `Stopped` → `ScheduleRequested` → `Scheduled` → ...
* A `RunOnceSchedule`: `ScheduleRequested` → `Scheduled` → `Running` → `Scheduled` → `DeleteRequested` → `Deleted`

## Hosting

Janitor doesn't depend on any specific host, so it can be used in any kind of application. The following example is a console app that uses the generic host and executes a task every 5 seconds. An ASP.NET Core application follows the same pattern.

```csharp
var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices(services =>
    {
        services.AddJanitor((sp, janitor) =>
        {
            janitor.Schedule(builder => builder
                .WithName("MyTask")
                .WithIntervalSchedule(TimeSpan.FromSeconds(5))
                .WithScheduledTask(async (CancellationToken cancellationToken) =>
                {
                    await Task.Delay(100, cancellationToken);
                    Console.WriteLine("Doing work");
                }));
        });
        services.AddHostedService<JanitorBackgroundService>();
    })
    .Build();

await host.RunAsync();
```

The `JanitorBackgroundService` is a [BackgroundService](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.hosting.backgroundservice) that starts the janitor:

```csharp
public class JanitorBackgroundService(IJanitor janitor) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => janitor.Start(stoppingToken);
}
```

When the host shuts down, the janitor stops every task, cancelling the `CancellationToken` of tasks that are executing, and waits for them to complete. The host only waits for this as long as its shutdown timeout allows (`HostOptions.ShutdownTimeout`).

## Testing

`Run` executes a task right away, which makes it easy to test the task itself:

```csharp
await janitor.Run("SendEmails");
```

To test scheduling without waiting for real time to pass, register a `TimeProvider` in the container. The janitor uses it instead of the system clock. `FakeTimeProvider` from the [Microsoft.Extensions.TimeProvider.Testing](https://www.nuget.org/packages/Microsoft.Extensions.TimeProvider.Testing) package lets the test move time forward:

```csharp
var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
services.AddSingleton<TimeProvider>(time);
services.AddJanitor();

// Schedule a task and start the janitor...

time.Advance(TimeSpan.FromMinutes(5));
```

Executions start in the background, so a test should wait for the effect it expects rather than assume that it has happened when `Advance` returns.

## Logging

Janitor logs through `ILogger<DefaultJanitor>`, using the `Janitor.DefaultJanitor` category. Failing tasks, state handlers and schedules are logged as errors. State changes and scheduling decisions are logged at the debug level.

## Upgrading from 1.x

Version 2 fixes a number of race conditions and makes the behaviour of each operation well defined, which comes with some breaking changes:

* Janitor targets .NET 10.
* Janitor comes with `CronSchedule`. If you have written a schedule class with that name, delete it in favour of the built-in one, or rename it. If both namespaces are imported, the name is ambiguous.
* The `Janitor` class, the default `IJanitor` implementation, has been renamed to `DefaultJanitor`, since a type with the same name as its namespace can't be referred to by its name outside of that namespace. Code that creates it directly needs to be updated, and so do log filters for the `Janitor.Janitor` category, which is now `Janitor.DefaultJanitor`.
* Only `IJanitor` changes the state of a task. `ScheduledTask` exposes `Name`, `Schedule`, `State` and `NextOccurrence`. Its other members, the constructors of `ScheduledTask` and `ScheduledTaskBuilder`, and `ScheduledTaskBuilder.Build` are no longer public.
* `Stop`, `Delete` and the shutdown of the janitor wait for an execution in progress to complete.
* Pausing an executing task lets the execution complete. The task becomes `Paused` afterwards.
* `Run` waits for an execution in progress before it starts, and is cancelled when the task is stopped or deleted. When it completes, the task returns to the state it was in (or `Failed` if the execution threw), rather than always ending up `Scheduled`. Before, running a paused task resumed it.
* Scheduling a task with the name of an existing task deletes the existing task. Before, the existing task kept running even though it could no longer be managed.
* A schedule that returns a point in time that has passed deletes the task, as described above. Before, the task was executed immediately.
* A schedule that throws an exception stops the task.
* The name, schedule and delegate are validated when the task is scheduled.
* `Start(CancellationToken)` throws an `InvalidOperationException` if the janitor is already running.
* State handlers are also invoked with `ScheduleRequested` when a task is scheduled, and receive the new state rather than whatever the state is when the handler runs.
* Scheduled tasks and state handlers don't inherit the `ExecutionContext` (`AsyncLocal` values, `Activity.Current`) of the code that scheduled or ran them.
