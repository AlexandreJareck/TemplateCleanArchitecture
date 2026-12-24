using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Interfaces.Auditing;
using Template.Application.Interfaces.Budgeting;
using Template.Application.Interfaces.Catalog;
using Template.Application.Interfaces.Files;
using Template.Application.Interfaces.Idempotency;
using Template.Application.Interfaces.Maintenance;
using Template.Application.Interfaces.Organization;
using Template.Application.Interfaces.Reporting;
using Template.Application.Interfaces.Repositories;
using Template.Application.Interfaces.Requisitions;
using Template.Application.Interfaces.Messaging;
using Template.Application.Interfaces.Sourcing;
using Template.Application.Interfaces.Suppliers;
using Template.Infrastructure.Persistence.Contexts;
using Template.Infrastructure.Persistence.Idempotency;
using Template.Infrastructure.Persistence.Maintenance;
using Template.Infrastructure.Persistence.Repositories;
using Template.Infrastructure.Persistence.Seeds;
using Template.Infrastructure.Persistence.Messaging;

namespace Template.Infrastructure.Persistence;

public static class ServiceRegistration
{
    public static IServiceCollection AddPersistenceInfrastructure(this IServiceCollection services, IConfiguration configuration, bool useInMemoryDatabase)
    {
        var includeDemoData = bool.TryParse(configuration["DemoData:Enabled"], out var enabled) && enabled;
        services.AddSingleton(new DemoDataInitializationSettings(includeDemoData));

        if (useInMemoryDatabase)
        {
            var databaseName = configuration["TestDatabaseName"] is { Length: > 0 } testDatabaseName
                ? $"{nameof(ApplicationDbContext)}-{testDatabaseName}"
                : nameof(ApplicationDbContext);
            var databaseRoot = new InMemoryDatabaseRoot();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseInMemoryDatabase(databaseName, databaseRoot));
        }
        else
        {
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseNpgsql(configuration.GetConnectionString("DefaultConnection")));
        }

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<ISessionFamilyRepository, SessionFamilyRepository>();
        services.AddScoped<IAccessLinkRepository, AccessLinkRepository>();
        services.AddScoped<ITwoStepRepository, TwoStepRepository>();
        services.AddScoped<AuditRecordRepository>();
        services.AddScoped<IAuditTrail>(provider => provider.GetRequiredService<AuditRecordRepository>());
        services.AddScoped<IAuditRecordReader>(provider => provider.GetRequiredService<AuditRecordRepository>());
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<IOperationalDataRetention, OperationalDataRetention>();
        services.AddScoped<IDepartmentRepository, DepartmentRepository>();
        services.AddScoped<ICostCenterRepository, CostCenterRepository>();
        services.AddScoped<IOrganizationSettingsRepository, OrganizationSettingsRepository>();
        services.AddScoped<IOrganizationSettingsLock, BudgetAllocationSettingsLock>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IUnitOfMeasureRepository, UnitOfMeasureRepository>();
        services.AddScoped<ICatalogItemRepository, CatalogItemRepository>();
        services.AddScoped<IFiscalPeriodRepository, FiscalPeriodRepository>();
        services.AddScoped<IBudgetAllocationRepository, BudgetAllocationRepository>();
        services.AddScoped<IPurchaseRequisitionRepository, PurchaseRequisitionRepository>();
        services.AddScoped<IRequisitionNumberAllocator, RequisitionNumberAllocator>();
        services.AddScoped<IOrganizationScopeReader, OrganizationScopeReader>();
        services.AddScoped<IRequisitionReferenceReader, RequisitionReferenceReader>();
        services.AddScoped<PostgreSqlMessagingStore>();
        services.AddScoped<IIntegrationEventOutbox>(provider => provider.GetRequiredService<PostgreSqlMessagingStore>());
        services.AddScoped<IOutboxStore>(provider => provider.GetRequiredService<PostgreSqlMessagingStore>());
        services.AddScoped<IProcurementEventEffectStore>(provider => provider.GetRequiredService<PostgreSqlMessagingStore>());
        services.AddScoped<INotificationDeliveryStore>(provider => provider.GetRequiredService<PostgreSqlMessagingStore>());
        services.AddScoped<IRequestForQuotationRepository, RequestForQuotationRepository>();
        services.AddScoped<ReportJobRepository>();
        services.AddScoped<IReportJobRepository>(provider => provider.GetRequiredService<ReportJobRepository>());
        services.AddScoped<IReportJobQueue>(provider => provider.GetRequiredService<ReportJobRepository>());
        services.AddScoped<IStoredFileRepository, StoredFileRepository>();
        services.AddScoped<IReportSourceReader, ReportSourceReader>();
        services.AddScoped<IRfqNumberAllocator, RfqNumberAllocator>();
        services.AddScoped<IRfqDeliveryReader, RfqDeliveryReader>();
        services.AddScoped<ISupplierSnapshotReader, SupplierSnapshotReader>();
        services.AddScoped<Template.Application.Interfaces.Approvals.IApprovalInstanceRepository, ApprovalInstanceRepository>();
        services.AddScoped<Template.Application.Interfaces.Approvals.IApprovalPolicyRepository, ApprovalPolicyRepository>();
        // Phase 32: purchase orders, receipts, the gapless order counter, the transactional Inbox and the supplier notifier.
        services.AddScoped<Template.Application.Interfaces.Purchasing.IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<Template.Application.Interfaces.Purchasing.IPurchaseOrderNumberAllocator, PurchaseOrderNumberAllocator>();
        services.AddScoped<Template.Application.Interfaces.Purchasing.IReceiptRepository, ReceiptRepository>();
        services.AddScoped<Template.Application.Interfaces.Purchasing.IReceiptNumberAllocator, ReceiptNumberAllocator>();
        services.AddScoped<Template.Application.Interfaces.Purchasing.ITransactionalInbox, TransactionalInbox>();
        services.AddScoped<Template.Application.Interfaces.Purchasing.ISupplierOrderNotifier, SupplierOrderNotifier>();
        services.AddScoped<Template.Application.Interfaces.Email.IEmailDeliveryQueue, EmailDeliveryQueue>();

        return services;
    }

    /// <summary>
    /// Applies application migrations (relational providers only) and seeds the default products.
    /// Keeps <see cref="ApplicationDbContext"/> inside this project.
    /// </summary>
    public static async Task InitializeApplicationDatabaseAsync(this IServiceProvider services, bool applyMigrations, bool seedDefaultData = true)
    {
        var context = services.GetRequiredService<ApplicationDbContext>();
        if (applyMigrations)
            await context.Database.MigrateAsync();
        else if (context.Database.IsInMemory())
            // Model seed data (approval policy version 1, APR-017) is applied by migrations; the in-memory provider needs EnsureCreated.
            await context.Database.EnsureCreatedAsync();

        if (seedDefaultData)
        {
            var settings = services.GetRequiredService<DemoDataInitializationSettings>();
            await DefaultData.SeedAsync(context, settings.Enabled);
        }
    }

    /// <summary>Readiness probe of the application database (EF Core <c>CanConnectAsync</c>), without exposing the context.</summary>
    public static Task<bool> CanConnectToApplicationDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<ApplicationDbContext>().Database.CanConnectAsync(cancellationToken);

    private sealed record DemoDataInitializationSettings(bool Enabled);
}
