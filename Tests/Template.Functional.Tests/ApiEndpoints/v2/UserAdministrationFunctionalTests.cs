using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Template.Application.Interfaces.Access;
using Template.Application.Security;
using Template.Functional.Tests.Common;
using Template.Functional.Tests.Security;
using Template.Infrastructure.Identity.Models;
using Template.Infrastructure.Identity.Seeds;
using static Template.Functional.Tests.Security.SecurityTestSupport;

namespace Template.Functional.Tests.ApiEndpoints.v2;

/// <summary>User administration through the real pipeline (USR-001..006).</summary>
public sealed class UserAdministrationFunctionalTests(CustomWebApplicationFactory<Program> factory) : IClassFixture<CustomWebApplicationFactory<Program>>
{
    private const string Users = MasterDataRoutes.Users;
    private const string Reason = "Left the company today.";

    private static string NewName() => "usr" + Guid.NewGuid().ToString("N")[..12];

    private static object NewUser(string userName, params string[] roles) =>
        new { userName, displayName = "Synthetic Person", email = $"{userName}@example.invalid", temporaryPassword = SyntheticPassword, roles };

    private static async Task<(string Id, string ETag)> CreateAsync(ApiUser admin, string userName, params string[] roles)
    {
        var (body, etag) = await admin.CreateAsync(Users, NewUser(userName, roles));
        return (body.GetProperty("userId").GetString()!, etag);
    }

    private static async Task<JsonElement> MeAsync(SessionClient session)
    {
        using var response = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.MeRoute);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await SessionClient.ReadJsonAsync(response);
    }

    [Fact]
    public async Task T_USR_002_b_ANewUser_HasNoPermission_UntilTheTemporaryPasswordIsChanged()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = NewName();
        await CreateAsync(admin, userName, SeededRoles.Auditor);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);

        var before = await MeAsync(session);
        before.GetProperty("mustChangePassword").GetBoolean().ShouldBeTrue();
        before.GetProperty("permissions").GetArrayLength().ShouldBe(0);
        using (var denied = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.AuditRoute))
            denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using (var same = await session.Client.PutJsonWithTokenAsync(ApiRoutes.V2.Account.ChangePassword,
            new { password = SyntheticPassword, confirmPassword = SyntheticPassword }, session.AccessToken))
            same.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (var changed = await session.Client.PutJsonWithTokenAsync(ApiRoutes.V2.Account.ChangePassword,
            new { password = NewSyntheticPassword, confirmPassword = NewSyntheticPassword }, session.AccessToken))
            changed.StatusCode.ShouldBe(HttpStatusCode.OK);

        await session.LoginOkAsync(userName, NewSyntheticPassword);
        (await MeAsync(session)).GetProperty("mustChangePassword").GetBoolean().ShouldBeFalse();
        using var allowed = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.AuditRoute);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task T_USR_001_c_Create_ReturnsTheUserWithoutThePassword_AndRefusesARepeatedName()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = NewName();

        using var created = await admin.SendAsync(HttpMethod.Post, Users, NewUser(userName, SeededRoles.Buyer));
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var text = await created.Content.ReadAsStringAsync();
        text.ShouldNotContain(SyntheticPassword);
        created.Headers.Location!.ToString().ShouldEndWith(JsonDocument.Parse(text).RootElement.GetProperty("userId").GetString()!);

        using var repeated = await admin.SendAsync(HttpMethod.Post, Users, NewUser(userName.ToUpperInvariant()));
        repeated.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ApiUser.CodeAsync(repeated)).ShouldBe("user.name-duplicate");
        using var badName = await admin.SendAsync(HttpMethod.Post, Users, NewUser("with space"));
        badName.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ApiUser.ReadAsync(badName)).GetProperty("errors").TryGetProperty("userName", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task T_USR_006_b_ABlockedUser_LosesAccessAtOnce_AndCannotSignInByAnyRoute()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = await SessionUsers.CreateAsync(factory.Services, SeededRoles.Auditor);
        var (id, etag) = await FindAsync(admin, userName);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);

        using (var blocked = await admin.PostAsync($"{Users}/{id}/deactivate", new { reason = Reason }, etag))
        {
            blocked.StatusCode.ShouldBe(HttpStatusCode.OK, await blocked.Content.ReadAsStringAsync());
            etag = blocked.Headers.ETag!.Tag;
        }

        using (var bearer = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.MeRoute))
            bearer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (var refresh = await session.RefreshAsync())
            refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (var login = await SessionClient.Create(factory).LoginAsync(userName, SyntheticPassword))
        {
            login.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ApiUser.CodeAsync(login)).ShouldBe("auth.invalid-credentials");
        }

        using (var legacy = await admin.SendAsync(HttpMethod.Post, ApiRoutes.V2.Account.Authenticate, new { userName, password = SyntheticPassword }))
            legacy.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using (var again = await admin.PostAsync($"{Users}/{id}/reactivate", null, etag))
            again.StatusCode.ShouldBe(HttpStatusCode.OK);
        await SessionClient.Create(factory).LoginOkAsync(userName);
    }

    [Fact]
    public async Task ATokenOfABlockedUser_IsRefused_EvenWithACurrentStampAndSession()
    {
        var userName = await SessionUsers.CreateAsync(factory.Services, SeededRoles.Auditor);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await manager.FindByNameAsync(userName))!;
            user.LockoutEnd = DateTimeOffset.MaxValue; // no new stamp, no revoked session: the race of a sign-in in flight
            (await manager.UpdateAsync(user)).Succeeded.ShouldBeTrue();
        }

        using var response = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.MeRoute);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task T_USR_003_b_NewRoles_AreEffectiveOnTheNextRequest_OfTheSameSession()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = await SessionUsers.CreateAsync(factory.Services, SeededRoles.Auditor);
        var (id, etag) = await FindAsync(admin, userName);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);

        using (var changed = await admin.PutAsync($"{Users}/{id}/roles", new { roles = new[] { SeededRoles.Requester } }, etag))
            changed.StatusCode.ShouldBe(HttpStatusCode.OK);

        using (var denied = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.AuditRoute))
            denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var stale = await admin.PutAsync($"{Users}/{id}/roles", new { roles = Array.Empty<string>() }, etag);
        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
    }

    [Fact]
    public async Task Reset_EndsTheSessions_AndOnlyTheTemporaryPasswordWorks()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = await SessionUsers.CreateAsync(factory.Services, SeededRoles.Auditor);
        var (id, etag) = await FindAsync(admin, userName);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);

        using (var reset = await admin.SendAsync(HttpMethod.Post, $"{Users}/{id}/reset-password", new { temporaryPassword = NewSyntheticPassword }, etag))
            reset.StatusCode.ShouldBe(HttpStatusCode.OK);

        using (var bearer = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.MeRoute))
            bearer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (var old = await session.LoginAsync(userName, SyntheticPassword))
            old.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await session.LoginOkAsync(userName, NewSyntheticPassword);
        (await MeAsync(session)).GetProperty("mustChangePassword").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task List_FiltersByRoleAndState_AndRolesAreListed()
    {
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var userName = NewName();
        var (id, etag) = await CreateAsync(admin, userName, SeededRoles.Receiver, SeededRoles.Buyer);

        async Task<JsonElement> ListAsync(string query)
        {
            using var response = await admin.GetAsync($"{Users}?q={userName}&{query}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            return (await ApiUser.ReadAsync(response)).GetProperty("items");
        }

        var item = (await ListAsync("isActive=true&role=Buyer")).EnumerateArray().ShouldHaveSingleItem();
        item.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).ShouldBe(["Buyer", "Receiver"]);
        item.TryGetProperty("email", out _).ShouldBeFalse();
        (await ListAsync("isActive=false")).GetArrayLength().ShouldBe(0);
        (await ListAsync("role=Auditor")).GetArrayLength().ShouldBe(0);

        using (var updated = await admin.PutAsync($"{Users}/{id}", new { displayName = "Renamed", email = (string?)null }, etag))
            (await ApiUser.ReadAsync(updated)).GetProperty("displayName").GetString().ShouldBe("Renamed");
        using var roles = await admin.GetAsync("/api/v2/roles");
        (await ApiUser.ReadAsync(roles)).EnumerateArray().Select(role => role.GetProperty("name").GetString()).ShouldBeSubsetOf([.. SeededRoles.All, "Admin"]);
    }

    [Fact]
    public async Task InitialAdministrator_IsCreatedOnce_OnlyWithoutAnotherAdministrator()
    {
        await using var isolated = new CustomWebApplicationFactory<Program>();
        await using var scope = isolated.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        await InitialAdministrator.SeedAsync(manager, null, null);
        (await Should.ThrowAsync<InvalidOperationException>(() => InitialAdministrator.SeedAsync(manager, "first.admin", " "))).Message.ShouldContain("InitialAdministrator:Password");
        (await Should.ThrowAsync<InvalidOperationException>(() => InitialAdministrator.SeedAsync(manager, "first.admin", "weakpassword"))).Message.ShouldNotContain("weakpassword");
        await InitialAdministrator.SeedAsync(manager, "first.admin", SyntheticPassword);
        await InitialAdministrator.SeedAsync(manager, "second.admin", SyntheticPassword);

        var admin = (await manager.GetUsersInRoleAsync(SeededRoles.Administrator)).ShouldHaveSingleItem();
        admin.UserName.ShouldBe("first.admin");
        admin.MustChangePassword.ShouldBeTrue();
    }

    [Fact]
    public async Task StoreRefusals_BecomeExpectedErrors()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IUserAdministration>();
        var missing = Guid.NewGuid();

        (await store.CreateAsync(new NewUserAccount(NewName(), "Weak", null, "weak", []), default)).Error!.FieldErrors!.Keys.ShouldBe(["temporaryPassword"]);
        (await store.FindAsync(missing, default)).ShouldBeNull();
        foreach (var error in new[]
        {
            await store.UpdateProfileAsync(missing, "Name", null, default),
            await store.SetRolesAsync(missing, [], default),
            await store.SetActiveAsync(missing, false, default),
            await store.ResetPasswordAsync(missing, SyntheticPassword, default),
            await store.SetPasswordAsync(missing, SyntheticPassword, default)
        })
            error!.Code.ShouldBe("not-found");
    }

    [Fact]
    public async Task AStaleStoredUser_IsAVersionMismatch()
    {
        var userName = await SessionUsers.CreateAsync(factory.Services);
        await using var first = factory.Services.CreateAsyncScope();
        var tracked = (await first.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync(userName))!;
        await using (var second = factory.Services.CreateAsyncScope())
            (await second.ServiceProvider.GetRequiredService<IUserAdministration>().UpdateProfileAsync(tracked.Id, "Second", null, default)).ShouldBeNull();

        var error = await first.ServiceProvider.GetRequiredService<IUserAdministration>().UpdateProfileAsync(tracked.Id, "First", null, default);

        error!.Code.ShouldBe("concurrency.version-mismatch");
    }

    private static async Task<(string Id, string ETag)> FindAsync(ApiUser admin, string userName)
    {
        using var list = await admin.GetAsync($"{Users}?q={userName}");
        var id = (await ApiUser.ReadAsync(list)).GetProperty("items")[0].GetProperty("userId").GetString()!;
        using var detail = await admin.GetAsync($"{Users}/{id}");
        return (id, detail.Headers.ETag!.Tag);
    }
}
