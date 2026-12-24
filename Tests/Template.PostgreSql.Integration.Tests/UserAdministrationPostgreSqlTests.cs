using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Template.Application.Common.Results;
using Template.Application.Features.Access.Links;
using Template.Application.Features.Access.TwoStep;
using Template.Application.Features.Access.Users;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.Application.Services.Access;
using Template.Application.Services.MasterData;
using Template.Domain.Access;
using Template.Domain.Auditing;
using Template.Infrastructure.Identity;
using Template.Infrastructure.Identity.Contexts;
using Template.Infrastructure.Identity.Models;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Persistence.Contexts;

namespace Template.PostgreSql.Integration.Tests;

/// <summary>
/// User administration on two real databases (Identity and application): one transaction at a time, the last
/// administrator under concurrency (USR-005), and no change without its audit record.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class UserAdministrationPostgreSqlTests(PostgreSqlFixture fixture) : IAsyncLifetime
{
    private const string Password = "Synthetic#2026";
    private const string Reason = "Left the company today.";
    private readonly string identityConnection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = $"identity_{Guid.NewGuid():N}" }.ConnectionString;
    private ServiceProvider provider = null!;

    public async Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = fixture.ConnectionString,
            ["ConnectionStrings:IdentityConnection"] = identityConnection,
            ["IdentitySettings:PasswordRequiredLength"] = "8",
            ["TwoStepSettings:Key"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48))
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPersistenceInfrastructure(configuration, useInMemoryDatabase: false);
        services.AddIdentityInfrastructure(configuration, useInMemoryDatabase: false);
        services.AddScoped<Template.Application.Interfaces.Email.IInternalRecipients, Template.Infrastructure.Identity.Sessions.IdentityInternalRecipients>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<Actor>();
        services.AddScoped<IAuthenticatedUserService>(scope => scope.GetRequiredService<Actor>());
        services.AddScoped<IRequestContext>(scope => scope.GetRequiredService<Actor>());
        services.AddScoped<SecurityAuditRecorder>();
        services.AddScoped<ISessionRevocationService, SessionRevocationService>();
        services.AddScoped<MasterDataWriter>();
        services.AddScoped<UserCommandHandlers>();
        services.AddSingleton(new AccessLinkChannel(true));
        services.AddScoped<AccessLinkService>();
        services.AddScoped<AccessLinkHandlers>();
        services.AddScoped<TwoStepVerifier>();
        services.AddScoped<TwoStepHandlers>();
        provider = services.BuildServiceProvider();

        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.InitializeIdentityDatabaseAsync(applyMigrations: true);
    }

    public async Task DisposeAsync() => await provider.DisposeAsync();

    [Fact]
    public async Task Migration_KeepsExistingUsersWithoutAForcedChange_AndRollsBack()
    {
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityContext>();
        var migrator = context.Database.GetService<IMigrator>();

        await migrator.MigrateAsync("20250326223511_InitialPostgresMigration");
        await migrator.MigrateAsync();

        (await context.Users.AsNoTracking().ToListAsync()).ShouldAllBe(user => !user.MustChangePassword);
    }

    [Fact]
    public async Task T_USR_005_b_AdministratorsBlockingEachOther_AlwaysLeaveOne()
    {
        for (var round = 0; round < 5; round++)
        {
            var first = await AddAsync(SeededRoles.Administrator);
            var second = await AddAsync(SeededRoles.Administrator);

            var results = await Task.WhenAll(
                RunAsync(first, second, (handlers, version) => handlers.Handle(new DeactivateUserCommand(second, version, Reason), default)),
                RunAsync(second, first, (handlers, version) => handlers.Handle(new ChangeUserRolesCommand(first, version, []), default)));

            results.Count(result => result.IsSuccess).ShouldBe(1);
            results.Single(result => !result.IsSuccess).Error!.Code.ShouldBe(ProblemCodes.UserLastAdministrator);
            await RemoveRolesAsync(first, second);
        }
    }

    [Fact]
    public async Task ConcurrentChanges_OfTheSameVersion_HaveOneWinner()
    {
        var actor = await AddAsync(SeededRoles.Administrator);
        var user = await AddAsync(SeededRoles.Buyer);

        var version = (await FindAsync(user)).Version;
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(index =>
            RunAsync(actor, user, (handlers, _) => handlers.Handle(new UpdateUserCommand(user, version, $"Name {index}", null), default))));

        results.Count(result => result.IsSuccess).ShouldBe(1);
        results.Where(result => !result.IsSuccess).ShouldAllBe(result => result.Error!.Code == ProblemCodes.VersionMismatch);
        await RemoveRolesAsync(actor);
    }

    [Fact]
    public async Task T_SEC_014_d_ParallelUsesOfOneCode_HaveOneWinner_AndTheTableRollsBack()
    {
        var user = await AddAsync(SeededRoles.Buyer);
        var codes = provider.GetRequiredService<ITwoStepCodes>();
        var recovery = codes.CreateRecoveryCodes(user);
        await using (var scope = provider.CreateAsyncScope())
        {
            var item = TwoStepSignIn.Start(user, codes.CreateKey(user, "synthetic").ProtectedKey, DateTime.UtcNow);
            item.Enable(1, recovery.Select(code => code.Hash), DateTime.UtcNow);
            scope.ServiceProvider.GetRequiredService<ITwoStepRepository>().Add(item);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var scope = provider.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<Actor>().UserId = user.ToString();
            return await scope.ServiceProvider.GetRequiredService<TwoStepHandlers>().Handle(new ReplaceRecoveryCodesCommand(recovery[0].Code), default);
        }));

        results.Count(result => result.IsSuccess).ShouldBe(1);
        await using var check = provider.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await context.Set<TwoStepSignIn>().AsNoTracking().SingleAsync(item => item.Id == user);
        stored.RecoveryCodeHashes.Count.ShouldBe(TwoStepPolicy.RecoveryCodeCount);
        stored.RecoveryCodeHashes.ShouldNotContain(recovery[1].Hash);
        (await context.Set<AuditRecord>().AsNoTracking().CountAsync(record => record.ResourceId == user.ToString() && record.Action == TwoStepVerifier.RecoveryCodesReplaced)).ShouldBe(1);
    }

    [Fact]
    public async Task ConcurrentCreates_OfTheSameName_HaveOneWinner()
    {
        var actor = await AddAsync(SeededRoles.Administrator);
        var name = $"new{Guid.NewGuid():N}";

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            RunAsync(actor, actor, (handlers, _) => handlers.Handle(new CreateUserCommand(name, "New", null, Password, [SeededRoles.Buyer]), default))));

        results.Count(result => result.IsSuccess).ShouldBe(1);
        results.Where(result => !result.IsSuccess).ShouldAllBe(result => result.Error!.Code == ProblemCodes.UserNameDuplicate);
        await RemoveRolesAsync(actor);
    }

    [Fact]
    public async Task T_APR_018_f_ABlockedUser_ReceivesNoRoleMessage()
    {
        var actor = await AddAsync(SeededRoles.Administrator);
        var active = await AddAsync(SeededRoles.ProcurementManager);
        var blocked = await AddAsync(SeededRoles.ProcurementManager);
        (await RunAsync(actor, blocked, (handlers, version) => handlers.Handle(new DeactivateUserCommand(blocked, version, Reason), default))).IsSuccess.ShouldBeTrue();

        await using var scope = provider.CreateAsyncScope();
        var recipients = scope.ServiceProvider.GetRequiredService<Template.Application.Interfaces.Email.IInternalRecipients>();
        var members = await recipients.ListActiveMembersAsync(SeededRoles.ProcurementManager, default);
        members.ShouldContain(active);
        members.ShouldNotContain(blocked);
        members.ShouldNotContain(actor);
        var found = (await recipients.FindAsync(active, default)).ShouldNotBeNull();
        (found.DisplayName, found.Email, found.IsActive).ShouldBe(("Synthetic", null, true));
        (await recipients.FindAsync(blocked, default)).ShouldNotBeNull().IsActive.ShouldBeFalse();
        (await recipients.FindAsync(Guid.NewGuid(), default)).ShouldBeNull();
        await RemoveRolesAsync(actor, active);
    }

    [Fact]
    public async Task AFailedAudit_RollsBackTheChange()
    {
        var actor = await AddAsync(SeededRoles.Administrator);
        var user = await AddAsync(SeededRoles.Buyer);
        await using var application = fixture.CreateContext();
        await application.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_user_audit() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'synthetic audit failure'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER reject_user_audit BEFORE INSERT ON "AuditRecords" FOR EACH ROW EXECUTE FUNCTION reject_user_audit();
            """);
        try
        {
            await Should.ThrowAsync<Exception>(() =>
                RunAsync(actor, user, (handlers, version) => handlers.Handle(new DeactivateUserCommand(user, version, Reason), default)));
        }
        finally
        {
            await application.Database.ExecuteSqlRawAsync("""DROP TRIGGER reject_user_audit ON "AuditRecords"; DROP FUNCTION reject_user_audit();""");
        }

        (await FindAsync(user)).IsActive.ShouldBeTrue();
        (await RunAsync(actor, user, (handlers, version) => handlers.Handle(new DeactivateUserCommand(user, version, Reason), default))).Value.IsActive.ShouldBeFalse();
        (await FindAsync(user)).IsActive.ShouldBeFalse();
        (await application.Set<AuditRecord>().AsNoTracking().Where(record => record.ResourceId == user.ToString()).ToListAsync())
            .ShouldHaveSingleItem().Action.ShouldBe("access.user.deactivated");
        await RemoveRolesAsync(actor);
    }

    [Fact]
    public async Task T_SEC_011_e_ParallelUsesOfOneLink_ChangeThePasswordOnce()
    {
        var user = await AddAsync(SeededRoles.Buyer, "one.use@example.invalid");
        (await LinksAsync(handlers => handlers.Handle(new RequestAccessLinkCommand("ONE.USE@example.invalid"), default))).IsSuccess.ShouldBeTrue();
        var (token, hash) = provider.GetRequiredService<IAccessLinkTokens>().Create();
        await using (var context = fixture.CreateContext())
        {
            var link = await context.Set<AccessLink>().SingleAsync(candidate => candidate.Id == user);
            link.Issue(hash, DateTime.UtcNow);
            await context.SaveChangesAsync();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(index =>
            LinksAsync(handlers => handlers.Handle(new RedeemAccessLinkCommand(token, $"{Password}{index}"), default))));

        results.Count(result => result.IsSuccess).ShouldBe(1);
        results.Where(result => !result.IsSuccess).ShouldAllBe(result => result.Error!.Code == ProblemCodes.AccessLinkInvalid);
        await using var check = fixture.CreateContext();
        (await check.Set<AuditRecord>().CountAsync(record => record.ResourceId == user.ToString() && record.Action == "access.link.used")).ShouldBe(1);
        var stored = await check.Set<AccessLink>().AsNoTracking().SingleAsync(candidate => candidate.Id == user);
        stored.TokenHash.ShouldBeNull();
        stored.ClosedAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task T_SEC_012_c_ParallelRequests_QueueOneMessage_AndAllGetTheSameAnswer()
    {
        var address = $"{Guid.NewGuid():N}@example.invalid";
        var user = await AddAsync(SeededRoles.Buyer, address);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            LinksAsync(handlers => handlers.Handle(new RequestAccessLinkCommand(address), default))));

        results.ShouldAllBe(result => result.IsSuccess);
        await using var context = fixture.CreateContext();
        (await context.Set<Template.Infrastructure.Persistence.Messaging.NotificationDelivery>().CountAsync(delivery => delivery.RecipientId == user)).ShouldBe(1);
    }

    private async Task<Result> LinksAsync(Func<AccessLinkHandlers, Task<Result>> run)
    {
        await using var scope = provider.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<AccessLinkHandlers>());
    }

    private async Task<Result<UserView>> RunAsync(
        Guid actor, Guid target, Func<UserCommandHandlers, long, Task<Result<UserView>>> run)
    {
        var version = (await FindAsync(target)).Version;
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Actor>().UserId = actor.ToString();
        return await run(scope.ServiceProvider.GetRequiredService<UserCommandHandlers>(), version);
    }

    private async Task<UserAccount> FindAsync(Guid id)
    {
        await using var scope = provider.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IUserAdministration>().FindAsync(id, default))!;
    }

    private async Task<Guid> AddAsync(string role, string? email = null)
    {
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = $"syn{Guid.NewGuid():N}", Name = "Synthetic", Email = email };
        (await manager.CreateAsync(user, Password)).Succeeded.ShouldBeTrue();
        (await manager.AddToRoleAsync(user, role)).Succeeded.ShouldBeTrue();
        return user.Id;
    }

    /// <summary>Each test owns its administrators, so none of them hides a missing check in another round.</summary>
    private async Task RemoveRolesAsync(params Guid[] ids)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityContext>().UserRoles.Where(link => ids.Contains(link.UserId)).ExecuteDeleteAsync();
    }

    private sealed class Actor : IAuthenticatedUserService, IRequestContext
    {
        public string? UserId { get; set; }
        public string? UserName => "synthetic";
        public string CorrelationId => "postgres-user-administration";
    }

    private sealed class SystemClock : IClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
