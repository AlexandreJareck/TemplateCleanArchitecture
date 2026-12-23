using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Template.Application.Interfaces;
using Template.Domain.Budgeting;
using Template.Domain.Organization;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Persistence.Contexts;
using Template.Infrastructure.Persistence.Seeds;

namespace Template.Integration.Tests.Data;

/// <summary>
/// Startup initialization of the application database through the Persistence registration (Phase 21: WebApi no longer
/// resolves <see cref="ApplicationDbContext"/> itself). The relational migration path is covered by the PostgreSQL suite.
/// </summary>
public sealed class ApplicationDatabaseInitializationTests
{
    [Fact]
    public async Task InitializeApplicationDatabaseAsync_SeedsDefaultProductsOnce()
    {
        await using var provider = CreateProvider();

        for (var run = 0; run < 2; run++)
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.InitializeApplicationDatabaseAsync(applyMigrations: false);
        }

        await using var verification = provider.CreateAsyncScope();
        var products = await verification.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Products.AsNoTracking().OrderBy(product => product.BarCode).ToListAsync();

        products.Count.ShouldBe(5);
        products.Select(product => product.BarCode)
            .ShouldBe(["111111111111", "222222222222", "333333333333", "444444444444", "555555555555"]);
    }

    [Fact]
    public async Task DemoData_HasAnOpenBudgetForThisYearAndTheNext_SoItSurvivesTheTurnOfTheYear()
    {
        await using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await DemoApplicationData.SeedAsync(context);
        await DemoApplicationData.SeedAsync(context);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var periods = await context.Set<FiscalPeriod>().AsNoTracking().ToListAsync();
        periods.Count.ShouldBe(2);
        var costCenters = await context.Set<CostCenter>().CountAsync();
        foreach (var day in new[] { today, today.AddYears(1) })
        {
            var period = periods.Single(candidate => candidate.StartDate <= day && day <= candidate.EndDate);
            period.Status.ShouldBe(FiscalPeriodStatus.Open);
            (await context.Set<BudgetAllocation>().CountAsync(allocation => allocation.FiscalPeriodId == period.Id)).ShouldBe(costCenters);
        }
    }

    private static ServiceProvider CreateProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["TestDatabaseName"] = Guid.NewGuid().ToString("N") })
            .Build();
        var services = new ServiceCollection();
        services.AddPersistenceInfrastructure(configuration, useInMemoryDatabase: true);
        services.AddScoped<IAuthenticatedUserService>(_ => new AuthenticatedUserService(Guid.NewGuid().ToString(), "seed-test"));
        return services.BuildServiceProvider();
    }
}
