using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Template.Application;
using Template.Application.Interfaces;
using Template.Application.Features.Email;
using Template.Infrastructure.Email;
using Template.Infrastructure.Files;
using Template.Infrastructure.Identity;
using Template.Infrastructure.Integrations;
using Template.Infrastructure.Messaging;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Reporting;
using Template.Infrastructure.Workflow;
using Template.Worker;

if (args is ["--health-probe", var probeUrl])
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var response = await client.GetAsync(probeUrl);
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception) { return 1; }
}

var builder = WebApplication.CreateBuilder(args);
var useInMemoryDatabase = builder.Configuration.GetValue<bool>("UseInMemoryDatabase");
builder.Services.AddApplicationLayer();
builder.Services.AddSingleton<IAuthenticatedUserService, WorkerAuthenticatedUser>();
builder.Services.AddScoped<WorkerRequestContext>();
builder.Services.AddScoped<IRequestContext>(provider => provider.GetRequiredService<WorkerRequestContext>());
builder.Services.AddScoped<IInboundCorrelation>(provider => provider.GetRequiredService<WorkerRequestContext>());
builder.Services.AddSingleton<Template.Application.Interfaces.Access.IPermissionReader, WorkerPermissions>();
builder.Services.AddPersistenceInfrastructure(builder.Configuration, useInMemoryDatabase);
builder.Services.AddProcurementMessagingInfrastructure(builder.Configuration, useBroker: true);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IValidateOptions<OutboxDispatchSettings>, OutboxDispatchSettingsValidator>();
builder.Services.AddOptions<OutboxDispatchSettings>()
    .Bind(builder.Configuration.GetSection(OutboxDispatchSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddHostedService<OutboxDispatcherService>();
// Phase 30: report execution (PDF/XLSX rendering, private blob storage) and the retention pass.
builder.Services.AddFilesInfrastructure(builder.Configuration, useInMemoryStorage: useInMemoryDatabase);
builder.Services.AddReportingInfrastructure(builder.Configuration);
builder.Services.AddSingleton<IValidateOptions<ReportWorkerSettings>, ReportWorkerSettingsValidator>();
builder.Services.AddOptions<ReportWorkerSettings>()
    .Bind(builder.Configuration.GetSection(ReportWorkerSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddHostedService<ReportWorkerService>();
// Phase 31: starts approval orchestrations for submitted awards (APR-001) and runs the reconciliation sweep (APR-016).
builder.Services.AddWorkflowInfrastructure(builder.Configuration, useInMemoryClient: useInMemoryDatabase);
builder.Services.AddSingleton<IValidateOptions<ApprovalReconciliationSettings>, ApprovalReconciliationSettingsValidator>();
builder.Services.AddOptions<ApprovalReconciliationSettings>()
    .Bind(builder.Configuration.GetSection(ApprovalReconciliationSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddHostedService<ApprovalReconciliationService>();
// Phase 33 (D33-1): recurring RFQ close at the deadline (SRC-012) and requisition expiry (REQ-009). Closing computes
// the comparison through the PTAX resolver, so the Worker composes the enrichment ports like the WebApi (disabled
// providers in every committed profile).
builder.Services.AddIntegrationsInfrastructure(builder.Configuration, useExternalProviders: !builder.Environment.IsEnvironment("Test"));
builder.Services.AddSingleton<IValidateOptions<ScheduledSweepSettings>, ScheduledSweepSettingsValidator>();
builder.Services.AddOptions<ScheduledSweepSettings>()
    .Bind(builder.Configuration.GetSection(ScheduledSweepSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<ScheduledSweepService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<ScheduledSweepService>());
// Operational data retention (NFR §5): expired idempotency records, completed Inbox entries and old session families.
builder.Services.AddSingleton<IValidateOptions<DataRetentionSettings>, DataRetentionSettingsValidator>();
builder.Services.AddOptions<DataRetentionSettings>()
    .Bind(builder.Configuration.GetSection(DataRetentionSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<DataRetentionService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<DataRetentionService>());
// E-mail deliveries (SRC-022, PUR-007): SMTP adapter and the queue dispatcher; disabled unless EmailSettings:Enabled.
builder.Services.AddEmailInfrastructure(builder.Configuration);
if (!useInMemoryDatabase && builder.Configuration.GetValue<bool>("EmailSettings:Enabled")
    && string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("IdentityConnection")))
    throw new InvalidOperationException("ConnectionStrings:IdentityConnection is required when EmailSettings:Enabled is true.");
builder.Services.AddIdentityRecipientsInfrastructure(builder.Configuration, useInMemoryDatabase);
builder.Services.AddScoped<EmailDeliveryProcessor>();
builder.Services.AddSingleton<IValidateOptions<EmailDispatchSettings>, EmailDispatchSettingsValidator>();
builder.Services.AddOptions<EmailDispatchSettings>()
    .Bind(builder.Configuration.GetSection(EmailDispatchSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<EmailDispatcherService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<EmailDispatcherService>());
// An in-flight report attempt hands its job back on shutdown; allow it to finish that bounded step.
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(45));

var app = builder.Build();
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.InitializeApplicationDatabaseAsync(applyMigrations: !useInMemoryDatabase, seedDefaultData: false);

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" }));
app.MapGet("/health/ready", async (IServiceScopeFactory scopeFactory, IConfiguration configuration, CancellationToken cancellationToken) =>
{
    await using var scope = scopeFactory.CreateAsyncScope();
    if (!await scope.ServiceProvider.CanConnectToApplicationDatabaseAsync(cancellationToken))
        return Results.Json(new { status = "Unhealthy", dependency = "application-database" }, statusCode: 503);
    var endpoint = Template.Infrastructure.Messaging.ServiceRegistration.GetMessageBrokerEndpoint(configuration);
    if (endpoint is null)
        return Results.Ok(new { status = "Degraded", dependency = "message-broker" });
    try
    {
        using var client = new TcpClient();
        await client.ConnectAsync(endpoint.Host, endpoint.Port, cancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
    }
    catch (Exception exception) when (exception is SocketException or TimeoutException or OperationCanceledException)
    {
        return Results.Ok(new { status = "Degraded", dependency = "message-broker" });
    }

    // Blob storage only affects report outputs; an unreachable store degrades readiness, never fails it.
    if (configuration.GetSection(FileStorageSettings.SectionName).GetValue<bool>(nameof(FileStorageSettings.Enabled)))
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var probe = scope.ServiceProvider.GetRequiredService<IFileStorageProbe>();
        if (!await probe.IsAvailableAsync(timeout.Token))
            return Results.Ok(new { status = "Degraded", dependency = "file-storage" });
    }

    return Results.Ok(new { status = "Healthy" });
});

await app.RunAsync();
return 0;

public partial class Program;
