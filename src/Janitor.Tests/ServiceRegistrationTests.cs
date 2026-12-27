using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Janitor.Tests;

public class ServiceRegistrationTests
{
    [Fact]
    public void ShouldAddJanitorWithConfig()
    {
        var configInvoked = false;
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();

        serviceCollection.AddJanitor((sp, janitor) => configInvoked = true);
        using var serviceProvider = serviceCollection.BuildServiceProvider();
        serviceProvider.GetRequiredService<IJanitor>();

        configInvoked.Should().BeTrue();
    }

    [Fact]
    public void ShouldAddJanitorWithoutConfig()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();

        serviceCollection.AddJanitor();
        using var serviceProvider = serviceCollection.BuildServiceProvider();

        serviceProvider.GetRequiredService<IJanitor>().Should().BeOfType<DefaultJanitor>();
    }

    [Fact]
    public void ShouldAddJanitorWithoutLogging()
    {
        var serviceCollection = new ServiceCollection();

        serviceCollection.AddJanitor();
        using var serviceProvider = serviceCollection.BuildServiceProvider();

        serviceProvider.GetRequiredService<IJanitor>().Should().NotBeNull();
    }

    [Fact]
    public async Task ShouldUseTimeProviderFromContainer()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2030, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TimeProvider>(time);
        serviceCollection.AddJanitor((sp, janitor) => janitor.Schedule(builder => builder
            .WithName("Task")
            .WithSchedule(new IntervalSchedule(TimeSpan.FromHours(1)))
            .WithScheduledTask(() => { })));
        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var janitor = serviceProvider.GetRequiredService<IJanitor>();
        using var cts = new CancellationTokenSource();

        var run = janitor.Start(cts.Token);
        await Wait.Until(() => janitor.Single().NextOccurrence is not null, "the task to be scheduled");

        janitor.Single().NextOccurrence.Should().Be(new DateTime(2030, 6, 1, 1, 0, 0, DateTimeKind.Utc));
        await cts.CancelAsync();
        await run.WaitAsync(JanitorFixture.Timeout);
    }

    [Fact]
    public async Task ShouldCreateJanitorWithoutRegisteringIt()
    {
        await using var serviceProvider = new ServiceCollection().BuildServiceProvider();
        var janitor = new DefaultJanitor(serviceProvider, NullLogger<DefaultJanitor>.Instance);
        var executed = false;
        janitor.Schedule(builder => builder
            .WithName("Task")
            .WithSchedule(new IntervalSchedule(TimeSpan.FromHours(1)))
            .WithScheduledTask(() => { executed = true; }));

        await janitor.Run("Task");

        executed.Should().BeTrue();
    }
}
