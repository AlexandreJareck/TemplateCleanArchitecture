using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.Functional.Tests.Common;
using Template.Functional.Tests.Security;
using Template.Infrastructure.Identity.Models;
using static Template.Functional.Tests.Security.SecurityTestSupport;

namespace Template.Functional.Tests.ApiEndpoints.v2;

public sealed class AccessLinksWebApplicationFactory : CustomWebApplicationFactory<Program>
{
    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration { get; } =
        new Dictionary<string, string?> { ["EmailSettings:Enabled"] = "true", ["EmailSettings:ApplicationUrl"] = "https://app.example.test" };

    // The channel is read before the test configuration is applied.
    protected override void ConfigureTestServices(IServiceCollection services) => services.AddSingleton(new AccessLinkChannel(true));
}

/// <summary>First access and forgotten password through the real pipeline (SEC-011, SEC-012, USR-007).</summary>
public sealed class AccessLinksFunctionalTests(AccessLinksWebApplicationFactory factory) : IClassFixture<AccessLinksWebApplicationFactory>
{
    private const string Links = "/api/v2/auth/access-links";
    private const string Users = MasterDataRoutes.Users;

    [Fact]
    public async Task T_USR_007_c_ANewUser_ChoosesThePasswordWithTheLink_AndHasTheRolesAtOnce()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = "usr" + Guid.NewGuid().ToString("N")[..12];
        var (created, _) = await admin.CreateAsync(Users,
            new { userName, displayName = "Synthetic Person", email = $"{userName}@example.invalid", roles = new[] { SeededRoles.Auditor } });
        var id = created.GetProperty("userId").GetGuid();
        var session = SessionClient.Create(factory);
        using (var early = await session.LoginAsync(userName, SyntheticPassword))
            early.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var token = await IssueAsync(id);
        using var client = factory.CreateClient();

        using (var check = await client.PostAsJsonAsync($"{Links}/check", new { token }))
        {
            check.StatusCode.ShouldBe(HttpStatusCode.OK);
            check.Headers.CacheControl!.NoStore.ShouldBeTrue();
            var body = await ApiUser.ReadAsync(check);
            body.GetProperty("userName").GetString().ShouldBe(userName);
            body.GetProperty("purpose").GetString().ShouldBe("FirstAccess");
        }

        using (var weak = await client.PostAsJsonAsync($"{Links}/redeem", new { token, password = "weak" }))
            weak.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (var redeemed = await client.PostAsJsonAsync($"{Links}/redeem", new { token, password = SyntheticPassword }))
            redeemed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using (var again = await client.PostAsJsonAsync($"{Links}/redeem", new { token, password = NewSyntheticPassword }))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.Gone);
            (await ApiUser.CodeAsync(again)).ShouldBe("auth.access-link-invalid");
        }

        await session.LoginOkAsync(userName, SyntheticPassword);
        using var allowed = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.AuditRoute);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AForgottenPassword_IsReplaced_AndOpenSessionsEnd()
    {
        var userName = await SessionUsers.CreateAsync(factory.Services, SeededRoles.Auditor);
        var id = await SetEmailAsync(userName);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);
        using var client = factory.CreateClient();

        using (var known = await client.PostAsJsonAsync(Links, new { identifier = $"{userName}@EXAMPLE.invalid" }))
        using (var unknown = await client.PostAsJsonAsync(Links, new { identifier = "nobody@example.invalid" }))
        {
            known.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            unknown.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            (await known.Content.ReadAsStringAsync()).ShouldBe(await unknown.Content.ReadAsStringAsync());
        }

        await session.LoginOkAsync(userName); // the request alone changes nothing
        var token = await IssueAsync(id);
        using (var redeemed = await client.PostAsJsonAsync($"{Links}/redeem", new { token, password = NewSyntheticPassword }))
            redeemed.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using (var bearer = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.MeRoute))
            bearer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (var old = await session.LoginAsync(userName, SyntheticPassword))
            old.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await session.LoginOkAsync(userName, NewSyntheticPassword);
    }

    [Fact]
    public async Task APasswordChangedInTheMeantime_StopsTheLink_AndTheTemporaryOneIsRefused()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = await SessionUsers.CreateAsync(factory.Services);
        var id = await SetEmailAsync(userName);
        using (var sent = await admin.PostAsync($"{Users}/{id}/access-link", null, null))
            sent.StatusCode.ShouldBe(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        var token = await IssueAsync(id);
        await using (var scope = factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUserAdministration>().ResetPasswordAsync(id, NewSyntheticPassword, default)).ShouldBeNull();
        using var client = factory.CreateClient();
        using (var stale = await client.PostAsJsonAsync($"{Links}/check", new { token }))
            stale.StatusCode.ShouldBe(HttpStatusCode.Gone);

        using (var sent = await admin.PostAsync($"{Users}/{id}/access-link", null, null))
            sent.StatusCode.ShouldBe(HttpStatusCode.OK);
        token = await IssueAsync(id);
        using var same = await client.PostAsJsonAsync($"{Links}/redeem", new { token, password = NewSyntheticPassword });
        same.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ApiUser.ReadAsync(same)).GetProperty("errors").TryGetProperty("password", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task AForeignOrigin_IsRefused()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", "https://attacker.example");
        foreach (var route in new[] { Links, $"{Links}/check", $"{Links}/redeem" })
        {
            using var response = await client.PostAsJsonAsync(route, new { identifier = "ana", token = "t", password = SyntheticPassword });
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
    }

    /// <summary>Does what the Worker does when it composes the message.</summary>
    private async Task<string> IssueAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var link = (await scope.ServiceProvider.GetRequiredService<IAccessLinkRepository>().FindAsync(userId, default)).ShouldNotBeNull();
        var (token, hash) = scope.ServiceProvider.GetRequiredService<IAccessLinkTokens>().Create();
        link.Issue(hash, DateTime.UtcNow);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return token;
    }

    private async Task<Guid> SetEmailAsync(string userName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await manager.FindByNameAsync(userName))!;
        user.Email = $"{userName}@example.invalid";
        (await manager.UpdateAsync(user)).Succeeded.ShouldBeTrue();
        return user.Id;
    }
}

public sealed class AccessLinkLimitsFunctionalTests(RateLimitedWebApplicationFactory factory) : IClassFixture<RateLimitedWebApplicationFactory>
{
    private const string Links = "/api/v2/auth/access-links";

    [Fact]
    public async Task WithoutEmail_TheLinkIsUnavailable_AndRequestsAreLimitedByIdentifierAndAddress()
    {
        using var client = factory.CreateClient();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var unavailable = await client.PostAsJsonAsync(Links, new { identifier = "ana" });
            unavailable.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        using (var limited = await client.PostAsJsonAsync(Links, new { identifier = "ANA" }))
            limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        using (var other = await client.PostAsJsonAsync(Links, new { identifier = "eva" }))
            other.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        for (var attempt = 12; attempt < 100; attempt++)
        {
            using var guess = await client.PostAsJsonAsync($"{Links}/check", new { token = $"guess-{attempt}" });
            guess.StatusCode.ShouldBe(HttpStatusCode.Gone);
        }

        using var blocked = await client.PostAsJsonAsync($"{Links}/check", new { token = "guess" });
        blocked.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }
}
