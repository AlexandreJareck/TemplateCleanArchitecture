using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Template.Application.Interfaces.Messaging;
using Template.Application.Messaging.Procurement;

namespace Template.Worker.Tests;

/// <summary>
/// Outbox dispatch loop against port fakes (INT-004): a confirmed event is marked dispatched, a failed publish is
/// rescheduled by exception type without stopping the batch, a polling failure is retried, and cleanup uses the
/// configured retention.
/// </summary>
public sealed class OutboxDispatcherServiceTests
{
    [Fact]
    public async Task ConfirmedEvent_IsMarkedDispatched_AndAFailedOneIsRescheduledWithoutStoppingTheBatch()
    {
        var failing = Lease(attempts: 2);
        var confirmed = Lease(attempts: 0);
        var store = new FakeStore([failing, confirmed]);
        var publisher = new FakePublisher(failing.Envelope.EventId);

        await RunUntilAsync(store, publisher, () => store.Dispatched.Count == 1);

        store.Dispatched.ShouldBe([confirmed.Envelope.EventId]);
        var failure = store.Failed.ShouldHaveSingleItem();
        (failure.EventId, failure.Code, failure.MaxAttempts).ShouldBe((failing.Envelope.EventId, nameof(TimeoutException), 8));
        // First delay 1 s, two previous failures: 1 s * 2^2.
        (failure.NextAttemptAtUtc - failure.NowUtc).ShouldBe(TimeSpan.FromSeconds(4));
        publisher.Published.ShouldBe([failing.Envelope.EventId, confirmed.Envelope.EventId]);
        (failure.Owner, store.Owners.Distinct().Count()).ShouldBe((store.Owners[0], 1));
    }

    [Fact]
    public async Task PollingFailure_IsRetried_AndCleanupUsesTheRetentionWindow()
    {
        var lease = Lease(attempts: 0);
        var store = new FakeStore([lease]) { ClaimFailures = 1 };

        await RunUntilAsync(store, new FakePublisher(null), () => store.Cleanups.Count == 1);

        store.Dispatched.ShouldBe([lease.Envelope.EventId]);
        store.Claims.ShouldBeGreaterThanOrEqualTo(2);
        var cutoff = store.Cleanups.ShouldHaveSingleItem();
        (DateTime.UtcNow - cutoff).ShouldBe(TimeSpan.FromDays(7), TimeSpan.FromMinutes(1));
    }

    private static async Task RunUntilAsync(FakeStore store, FakePublisher publisher, Func<bool> done)
    {
        await using var provider = new ServiceCollection().AddSingleton<IOutboxStore>(store).BuildServiceProvider();
        using var service = new OutboxDispatcherService(
            provider.GetRequiredService<IServiceScopeFactory>(), publisher,
            Options.Create(new OutboxDispatchSettings { PollInterval = TimeSpan.FromMilliseconds(5) }),
            TimeProvider.System, NullLogger<OutboxDispatcherService>.Instance);
        await service.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        await service.StopAsync(CancellationToken.None);
        done().ShouldBeTrue("the dispatcher did not reach the expected state in time");
        service.ExecuteTask!.IsCompletedSuccessfully.ShouldBeTrue();
    }

    private static OutboxLease Lease(int attempts) => new(
        new IntegrationEventEnvelope(Guid.NewGuid(), "procurement.test", 1, DateTime.UtcNow.AddSeconds(-1), "worker-test", null, "Test",
            Guid.NewGuid(), "1", JsonSerializer.SerializeToElement(new { })), attempts, "fake");

    private sealed record Failure(Guid EventId, string Owner, DateTime NowUtc, DateTime NextAttemptAtUtc, int MaxAttempts, string Code);

    private sealed class FakePublisher(Guid? failing) : IProcurementEventPublisher
    {
        public List<Guid> Published { get; } = [];

        public Task PublishAsync(IntegrationEventEnvelope envelope, CancellationToken cancellationToken)
        {
            Published.Add(envelope.EventId);
            return envelope.EventId == failing ? throw new TimeoutException("synthetic") : Task.CompletedTask;
        }
    }

    private sealed class FakeStore(IReadOnlyList<OutboxLease> pending) : IOutboxStore
    {
        private IReadOnlyList<OutboxLease> next = pending;

        public int ClaimFailures { get; set; }
        public int Claims { get; private set; }
        public List<string> Owners { get; } = [];
        public List<Guid> Dispatched { get; } = [];
        public List<Failure> Failed { get; } = [];
        public List<DateTime> Cleanups { get; } = [];

        public Task<IReadOnlyList<OutboxLease>> ClaimAsync(
            string owner, DateTime nowUtc, TimeSpan leaseDuration, int batchSize, CancellationToken cancellationToken)
        {
            Claims++;
            Owners.Add(owner);
            if (Claims <= ClaimFailures)
                throw new InvalidOperationException("synthetic database outage");
            var batch = next;
            next = [];
            return Task.FromResult(batch);
        }

        public Task MarkDispatchedAsync(Guid eventId, string owner, DateTime dispatchedAtUtc, CancellationToken cancellationToken)
        {
            Dispatched.Add(eventId);
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(
            Guid eventId, string owner, DateTime nowUtc, DateTime nextAttemptAtUtc, int maxAttempts, string failureCode,
            CancellationToken cancellationToken)
        {
            Failed.Add(new Failure(eventId, owner, nowUtc, nextAttemptAtUtc, maxAttempts, failureCode));
            return Task.CompletedTask;
        }

        public Task<int> DeleteDispatchedBeforeAsync(DateTime cutoffUtc, int maxRows, CancellationToken cancellationToken)
        {
            Cleanups.Add(cutoffUtc);
            return Task.FromResult(0);
        }
    }
}
