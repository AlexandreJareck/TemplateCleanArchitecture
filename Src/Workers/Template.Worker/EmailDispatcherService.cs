#nullable enable
using Microsoft.Extensions.Options;
using Template.Application.Features.Email;
using Template.Application.Interfaces.Email;
using Template.Application.Logging;

namespace Template.Worker;

/// <summary>E-mail queue options of the Worker (<c>EmailDispatchSettings</c>); no secret.</summary>
public sealed class EmailDispatchSettings
{
    public const string SectionName = nameof(EmailDispatchSettings);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Messages of one pass, so a long queue never delays the shutdown.</summary>
    public int BatchSize { get; set; } = 20;

    public int MaxAttempts { get; set; } = 8;

    /// <summary>Must outlast one complete send; an interrupted attempt is repeated after it.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan FirstRetryDelay { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromHours(1);

    public EmailRetryPolicy ToPolicy() => new(MaxAttempts, LeaseDuration, FirstRetryDelay, MaxRetryDelay);
}

public sealed class EmailDispatchSettingsValidator : IValidateOptions<EmailDispatchSettings>
{
    public ValidateOptionsResult Validate(string? name, EmailDispatchSettings options) =>
        options.PollInterval >= TimeSpan.FromSeconds(1) && options.PollInterval <= TimeSpan.FromMinutes(5)
        && options.BatchSize is >= 1 and <= 500
        && options.MaxAttempts is >= 1 and <= 20
        // The adapter accepts a send timeout of up to 2 minutes.
        && options.LeaseDuration >= TimeSpan.FromMinutes(3) && options.LeaseDuration <= TimeSpan.FromHours(1)
        && options.FirstRetryDelay >= TimeSpan.FromSeconds(1)
        && options.MaxRetryDelay >= options.FirstRetryDelay && options.MaxRetryDelay <= TimeSpan.FromDays(1)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                "EmailDispatchSettings requires a 1 s-5 min poll interval, a 1-500 batch, 1-20 attempts, a 3 min-1 h lease "
                + "and a first retry of at least 1 s up to a maximum of 1 day.");
}

/// <summary>
/// Sends the queued e-mail deliveries. Each delivery uses its own scope; several Worker instances share the queue through
/// leases. An unexpected failure is logged by type and the delivery is repeated after its lease. A disabled channel
/// queues nothing, so the loop does not start.
/// </summary>
public sealed class EmailDispatcherService(
    IServiceScopeFactory scopes,
    IEmailSender sender,
    IOptions<EmailDispatchSettings> options,
    TimeProvider timeProvider,
    ILogger<EmailDispatcherService> logger) : BackgroundService
{
    private readonly string owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!sender.IsEnabled)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(options.Value.PollInterval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    /// <summary>Processes the due deliveries of one pass and returns how many; exposed for tests.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var processed = 0;
        try
        {
            for (; processed < settings.BatchSize; processed++)
            {
                await using var scope = scopes.CreateAsyncScope();
                var outcome = await scope.ServiceProvider.GetRequiredService<EmailDeliveryProcessor>()
                    .ProcessNextAsync(owner, settings.ToPolicy(), cancellationToken);
                if (outcome == EmailDeliveryOutcome.None)
                    break;
                WorkerMetrics.EmailDeliveries.Add(1, new KeyValuePair<string, object?>("outcome", outcome.ToString()));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            WorkerMetrics.EmailDeliveries.Add(1, new KeyValuePair<string, object?>("outcome", "Error"));
            logger.LogWarning(LogEvents.EmailDispatchFailed, "E-mail dispatch failed with {ExceptionType}; retrying", exception.GetType().Name);
        }

        return processed;
    }
}
