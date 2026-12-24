using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Template.Application.Security;
using Template.Functional.Tests.Common;
using Template.Functional.Tests.Security;
using Template.Infrastructure.Identity.Models;
using static Template.Functional.Tests.Security.SecurityTestSupport;

namespace Template.Functional.Tests.ApiEndpoints.v2;

public sealed class NoTwoStepKeyWebApplicationFactory : CustomWebApplicationFactory<Program>
{
    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration { get; } = new Dictionary<string, string?> { ["TwoStepSettings:Key"] = "" };
}

/// <summary>Two-step sign-in through the real pipeline (SEC-013..016, USR-008).</summary>
public sealed class TwoStepFunctionalTests(CustomWebApplicationFactory<Program> factory) : IClassFixture<CustomWebApplicationFactory<Program>>
{
    private const string Route = "/api/v2/account/two-step";

    [Fact]
    public async Task T_SEC_013_d_TheAccountAsksForACode_InEveryWayToSignIn()
    {
        var (userName, session, key, recovery) = await EnableAsync();

        using (var password = await session.LoginAsync(userName, SyntheticPassword))
        {
            password.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ApiUser.CodeAsync(password)).ShouldBe("auth.two-step-required");
            password.Headers.Contains("Set-Cookie").ShouldBeFalse();
        }
        using (var wrongPassword = await session.LoginAsync(userName, NewSyntheticPassword, code: await TwoStepTestCodes.CreateAsync(key, 0)))
            (await ApiUser.CodeAsync(wrongPassword)).ShouldBe("auth.invalid-credentials");

        // T-SEC-016-a: the older routes have no field for a code.
        using var client = factory.CreateClient();
        foreach (var route in new[] { ApiRoutes.V1.Account.Authenticate, "/api/v2/account/authenticate" })
        {
            using var legacy = await client.PostAsJsonAsync(route, new { userName, password = SyntheticPassword });
            // Version 1 reports every failure inside a 200 envelope.
            legacy.StatusCode.ShouldBe(route.StartsWith("/api/v1", StringComparison.Ordinal) ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
            var text = await legacy.Content.ReadAsStringAsync();
            text.ShouldContain("two-step sign-in");
            text.ShouldNotContain("\"ey");
        }

        var code = await TwoStepTestCodes.CreateAsync(key, 0);
        using (var accepted = await session.LoginAsync(userName, SyntheticPassword, code: code))
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        using (var replay = await session.LoginAsync(userName, SyntheticPassword, code: code))
        {
            replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ApiUser.CodeAsync(replay)).ShouldBe("auth.two-step-code-invalid");
        }

        using (var recovered = await session.LoginAsync(userName, SyntheticPassword, code: recovery[0]))
            recovered.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var again = await session.LoginAsync(userName, SyntheticPassword, code: recovery[0]))
            again.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await StatusAsync(session)).GetProperty("recoveryCodesLeft").GetInt32().ShouldBe(9);
    }

    [Fact]
    public async Task T_SEC_015_b_ThePersonReplacesTheCodes_AndTurnsTheSecondStepOff()
    {
        var (userName, session, key, recovery) = await EnableAsync();

        using (var wrong = await PostAsync(session, "disable", new { code = "abcde-fghjk" }))
        {
            // Not 401: the session is fine, only the code is not.
            wrong.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await ApiUser.CodeAsync(wrong)).ShouldBe("auth.two-step-code-invalid");
        }
        using (var replaced = await PostAsync(session, "recovery-codes", new { code = recovery[0] }))
        {
            replaced.StatusCode.ShouldBe(HttpStatusCode.OK);
            replaced.Headers.CacheControl!.NoStore.ShouldBeTrue();
        }
        using (var old = await PostAsync(session, "disable", new { code = recovery[1] }))
            old.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        using (var off = await PostAsync(session, "disable", new { code = await TwoStepTestCodes.CreateAsync(key, 0) }))
            off.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await StatusAsync(session)).GetProperty("isEnabled").GetBoolean().ShouldBeFalse();
        await session.LoginOkAsync(userName);
        using var repeated = await PostAsync(session, "disable", new { code = recovery[2] });
        repeated.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task T_SEC_014_c_AfterFiveWrongCodes_NotEvenARightOneWorks()
    {
        var (userName, session, key, recovery) = await EnableAsync();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var wrong = await session.LoginAsync(userName, SyntheticPassword, code: "abcde-fghjk");
            wrong.StatusCode.ShouldBe(attempt < 4 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests);
        }

        foreach (var valid in new[] { await TwoStepTestCodes.CreateAsync(key, 0), recovery[0] })
        {
            using var locked = await session.LoginAsync(userName, SyntheticPassword, code: valid);
            locked.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            (await ApiUser.CodeAsync(locked)).ShouldBe("auth.two-step-locked");
        }
    }

    [Fact]
    public async Task T_USR_008_b_AnAdministratorHelpsWhoLostThePhone()
    {
        var (userName, session, _, _) = await EnableAsync();
        var admin = await ApiUser.CreateAsync(factory, SeededRoles.Administrator);
        var url = $"{MasterDataRoutes.Users}/{await IdOfAsync(userName)}";
        using var read = await admin.GetAsync(url);
        (await ApiUser.ReadAsync(read)).GetProperty("twoStepEnabled").GetBoolean().ShouldBeTrue();
        var version = read.Headers.ETag!.Tag;

        using (var removed = await admin.PostAsync($"{url}/remove-two-step", new { reason = "Lost the phone yesterday." }, version))
        {
            removed.StatusCode.ShouldBe(HttpStatusCode.OK, await removed.Content.ReadAsStringAsync());
            (await ApiUser.ReadAsync(removed)).GetProperty("twoStepEnabled").GetBoolean().ShouldBeFalse();
        }

        using (var ended = await session.SendWithBearerAsync(HttpMethod.Get, SessionClient.MeRoute))
            ended.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await session.LoginOkAsync(userName);
        var buyer = await ApiUser.CreateAsync(factory, SeededRoles.Buyer);
        using var refused = await buyer.PostAsync($"{url}/remove-two-step", new { reason = "Lost the phone yesterday." }, version);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task TheSetup_NeedsThePassword_AndASession()
    {
        using var client = factory.CreateClient();
        using (var anonymous = await client.GetAsync(Route))
            anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(await SessionUsers.CreateAsync(factory.Services));
        using var wrong = await PostAsync(session, "setup", new { password = NewSyntheticPassword });
        wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ApiUser.ReadAsync(wrong)).GetProperty("errors").TryGetProperty("password", out _).ShouldBeTrue();
        using var early = await PostAsync(session, "enable", new { code = "123456" });
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    private async Task<(string UserName, SessionClient Session, string Key, string[] Recovery)> EnableAsync()
    {
        var userName = await SessionUsers.CreateAsync(factory.Services);
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(userName);
        using var setup = await PostAsync(session, "setup", new { password = SyntheticPassword });
        setup.StatusCode.ShouldBe(HttpStatusCode.OK, await setup.Content.ReadAsStringAsync());
        var key = (await ApiUser.ReadAsync(setup)).GetProperty("manualKey").GetString()!;
        // The previous step, so the tests can still use the code of the current one.
        using var enabled = await PostAsync(session, "enable", new { code = await TwoStepTestCodes.CreateAsync(key, -1) });
        enabled.StatusCode.ShouldBe(HttpStatusCode.OK, await enabled.Content.ReadAsStringAsync());
        return (userName, session, key, [.. (await ApiUser.ReadAsync(enabled)).GetProperty("recoveryCodes").EnumerateArray().Select(code => code.GetString()!)]);
    }

    private static Task<HttpResponseMessage> PostAsync(SessionClient session, string operation, object body) =>
        session.SendWithBearerAsync(HttpMethod.Post, $"{Route}/{operation}", body: body);

    private static async Task<JsonElement> StatusAsync(SessionClient session)
    {
        using var response = await session.SendWithBearerAsync(HttpMethod.Get, Route);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await ApiUser.ReadAsync(response);
    }

    private async Task<Guid> IdOfAsync(string userName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync(userName))!.Id;
    }
}

/// <summary>An installation without the key keeps working, without the feature.</summary>
public sealed class TwoStepUnavailableFunctionalTests(NoTwoStepKeyWebApplicationFactory factory) : IClassFixture<NoTwoStepKeyWebApplicationFactory>
{
    [Fact]
    public async Task TheSetup_Answers503()
    {
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(await SessionUsers.CreateAsync(factory.Services));
        using var status = await session.SendWithBearerAsync(HttpMethod.Get, "/api/v2/account/two-step");
        (await ApiUser.ReadAsync(status)).GetProperty("isAvailable").GetBoolean().ShouldBeFalse();
        using var setup = await session.SendWithBearerAsync(HttpMethod.Post, "/api/v2/account/two-step/setup", body: new { password = SyntheticPassword });
        setup.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await ApiUser.CodeAsync(setup)).ShouldBe("auth.two-step-unavailable");
    }
}
