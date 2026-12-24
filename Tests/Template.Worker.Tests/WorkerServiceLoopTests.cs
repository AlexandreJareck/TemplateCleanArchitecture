using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Template.Worker.Tests;

/// <summary>
/// Hosted-service behavior that does not need the composed host: option bounds, the <c>Enabled</c> switches, and
/// loops that survive a failing dependency and stop cleanly.
/// </summary>
[Collection("worker-metrics")] // Worker instruments are process-wide, so classes that observe failures never overlap.
public sealed class WorkerServiceLoopTests
{
    /// <summary>A scope without registrations, so every resolution fails like an unavailable dependency.</summary>
    private static readonly IServiceScopeFactory Broken = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    [Fact]
    public void DefaultSettings_AreValid_AndEachOutOfRangeValueIsRejected()
    {
        Accepts(new OutboxDispatchSettingsValidator(), new OutboxDispatchSettings());
        Rejects(new OutboxDispatchSettingsValidator(),
            new OutboxDispatchSettings { BatchSize = 0 },
            new OutboxDispatchSettings { PollInterval = TimeSpan.Zero },
            new OutboxDispatchSettings { LeaseDuration = TimeSpan.FromMilliseconds(1) },
            new OutboxDispatchSettings { MaxAttempts = 101 },
            new OutboxDispatchSettings { FirstRetryDelay = TimeSpan.Zero },
            new OutboxDispatchSettings { MaxRetryDelay = TimeSpan.FromMilliseconds(1) },
            new OutboxDispatchSettings { DispatchedRetention = TimeSpan.Zero },
            new OutboxDispatchSettings { CleanupInterval = TimeSpan.Zero });
        Accepts(new ReportWorkerSettingsValidator(), new ReportWorkerSettings());
        Rejects(new ReportWorkerSettingsValidator(),
            new ReportWorkerSettings { PollInterval = TimeSpan.FromMinutes(6) },
            new ReportWorkerSettings { MaxConcurrentJobs = 5 },
            new ReportWorkerSettings { MaintenanceInterval = TimeSpan.FromSeconds(9) },
            new ReportWorkerSettings { MaintenanceBatchSize = 0 });
        Accepts(new ApprovalReconciliationSettingsValidator(), new ApprovalReconciliationSettings());
        Rejects(new ApprovalReconciliationSettingsValidator(),
            new ApprovalReconciliationSettings { Interval = TimeSpan.FromSeconds(4) },
            new ApprovalReconciliationSettings { BatchSize = 501 });
        Accepts(new ScheduledSweepSettingsValidator(), new ScheduledSweepSettings());
        Rejects(new ScheduledSweepSettingsValidator(),
            new ScheduledSweepSettings { Interval = TimeSpan.FromDays(2) },
            new ScheduledSweepSettings { BatchSize = 0 });
        Accepts(new DataRetentionSettingsValidator(), new DataRetentionSettings());
        Rejects(new DataRetentionSettingsValidator(),
            new DataRetentionSettings { Interval = TimeSpan.FromSeconds(1) },
            new DataRetentionSettings { BatchSize = 5001 },
            new DataRetentionSettings { MaxBatchesPerRun = 0 },
            new DataRetentionSettings { InboxRetention = TimeSpan.FromHours(1) },
            new DataRetentionSettings { SessionFamilyRetention = TimeSpan.FromDays(-1) });
        Accepts(new EmailDispatchSettingsValidator(), new EmailDispatchSettings());
        Rejects(new EmailDispatchSettingsValidator(),
            new EmailDispatchSettings { PollInterval = TimeSpan.Zero },
            new EmailDispatchSettings { BatchSize = 0 },
            new EmailDispatchSettings { MaxAttempts = 21 },
            new EmailDispatchSettings { LeaseDuration = TimeSpan.FromMinutes(2) },
            new EmailDispatchSettings { FirstRetryDelay = TimeSpan.Zero },
            new EmailDispatchSettings { MaxRetryDelay = TimeSpan.FromSeconds(1) });
    }

    [Fact]
    public async Task DisabledServices_CompleteWithoutTouchingAnyDependency()
    {
        foreach (var service in Services(enabled: false, interval: TimeSpan.FromMilliseconds(1), []))
        {
            await service.StartAsync(CancellationToken.None);
            await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
            service.ExecuteTask!.IsCompletedSuccessfully.ShouldBeTrue(service.GetType().Name);
        }
    }

    [Fact]
    public async Task EnabledServices_KeepRunningWhileTheDependencyFails_AndStopCleanly()
    {
        var failures = new HashSet<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == WorkerMetrics.MeterName && instrument.Name.EndsWith("_failures", StringComparison.Ordinal))
                    meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            lock (failures)
                failures.Add(tags[0].Value!.ToString()!);
        });
        listener.Start();
        var warnings = new ConcurrentDictionary<string, int>();
        var services = Services(enabled: true, interval: TimeSpan.FromMilliseconds(5), warnings);
        foreach (var service in services)
            await service.StartAsync(CancellationToken.None);

        // One failing sweep or dataset never skips the others.
        string[] expected = ["rfq-close", "requisition-expiry", "idempotency-records", "inbox", "session-families"];
        // Every loop must have failed and tried again, whatever the speed of the machine, before the stop is checked.
        await WaitUntilAsync(() => Seen() && services.All(service => warnings.GetValueOrDefault(service.GetType().Name) > LoopCount(service)));
        foreach (var service in services)
        {
            service.ExecuteTask!.IsCompleted.ShouldBeFalse(service.GetType().Name);
            await service.StopAsync(CancellationToken.None);
            service.ExecuteTask!.IsCompletedSuccessfully.ShouldBeTrue(service.GetType().Name);
        }

        bool Seen()
        {
            lock (failures)
                return expected.All(failures.Contains);
        }
    }

    [Fact]
    public async Task EnabledServices_StopAtOnce_WhileWaitingForTheNextRound()
    {
        var warnings = new ConcurrentDictionary<string, int>();
        var services = Services(enabled: true, interval: TimeSpan.FromHours(1), warnings);
        foreach (var service in services)
            await service.StartAsync(CancellationToken.None);

        // The report loops, the three retention datasets and the e-mail queue run first and wait afterwards; the other services start by waiting.
        await WaitUntilAsync(() => warnings.GetValueOrDefault(nameof(ReportWorkerService)) == LoopCount(services[0])
            && warnings.GetValueOrDefault(nameof(DataRetentionService)) == 3
            && warnings.GetValueOrDefault(nameof(EmailDispatcherService)) == 1);
        foreach (var service in services)
        {
            await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            service.ExecuteTask!.IsCompletedSuccessfully.ShouldBeTrue(service.GetType().Name);
        }
        warnings.Keys.ShouldBe([nameof(ReportWorkerService), nameof(DataRetentionService), nameof(EmailDispatcherService)], ignoreOrder: true);
    }

    /// <summary>The report service runs its lanes and the maintenance loop side by side; the others run one loop.</summary>
    private static int LoopCount(BackgroundService service) => service is ReportWorkerService ? new ReportWorkerSettings().MaxConcurrentJobs + 1 : 1;

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        condition().ShouldBeTrue();
    }

    private static BackgroundService[] Services(bool enabled, TimeSpan interval, ConcurrentDictionary<string, int> warnings) =>
    [
        new ReportWorkerService(Broken, Options.Create(new ReportWorkerSettings { Enabled = enabled, PollInterval = interval, MaintenanceInterval = interval }),
            TimeProvider.System, new WarningCounter<ReportWorkerService>(warnings)),
        new ApprovalReconciliationService(Broken, Options.Create(new ApprovalReconciliationSettings { Enabled = enabled, Interval = interval }),
            TimeProvider.System, new WarningCounter<ApprovalReconciliationService>(warnings)),
        new ScheduledSweepService(Broken, Options.Create(new ScheduledSweepSettings { Enabled = enabled, Interval = interval }),
            TimeProvider.System, new WarningCounter<ScheduledSweepService>(warnings)),
        new DataRetentionService(Broken, Options.Create(new DataRetentionSettings { Enabled = enabled, Interval = interval }),
            TimeProvider.System, new WarningCounter<DataRetentionService>(warnings)),
        new EmailDispatcherService(Broken, new Channel(enabled), Options.Create(new EmailDispatchSettings { PollInterval = interval }),
            TimeProvider.System, new WarningCounter<EmailDispatcherService>(warnings))
    ];

    private sealed class Channel(bool enabled) : Template.Application.Interfaces.Email.IEmailSender
    {
        public bool IsEnabled => enabled;

        public Task SendAsync(Template.Application.Interfaces.Email.EmailMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class WarningCounter<T>(ConcurrentDictionary<string, int> warnings) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                warnings.AddOrUpdate(typeof(T).Name, 1, (_, count) => count + 1);
        }
    }

    private static void Accepts<T>(IValidateOptions<T> validator, T options) where T : class =>
        validator.Validate(null, options).Succeeded.ShouldBeTrue(typeof(T).Name);

    private static void Rejects<T>(IValidateOptions<T> validator, params T[] invalid) where T : class
    {
        for (var index = 0; index < invalid.Length; index++)
            validator.Validate(null, invalid[index]).Failed.ShouldBeTrue($"{typeof(T).Name} case {index}");
    }
}
