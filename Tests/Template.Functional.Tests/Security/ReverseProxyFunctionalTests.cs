using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Template.Functional.Tests.Common;

namespace Template.Functional.Tests.Security;

/// <summary>
/// SEC-007 behind a reverse proxy: every browser reaches the API from the proxy's address, so the client address must
/// come from the trusted proxy, and one person must not use up the refresh allowance of the others.
/// </summary>
public sealed class ReverseProxyFunctionalTests(ReverseProxyWebApplicationFactory factory) : IClassFixture<ReverseProxyWebApplicationFactory>
{
    private const string Proxy = "172.20.0.9";
    private const string Untrusted = "203.0.113.50";

    [Fact]
    public async Task PeopleBehindOneAddress_DoNotConsumeEachOthersRefreshes()
    {
        var busy = await LoggedInAsync("198.51.100.1");
        for (var attempt = 1; attempt <= 10; attempt++)
            (await busy.RefreshAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await busy.RefreshAsync()).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        var colleague = await LoggedInAsync("198.51.100.1");

        (await colleague.RefreshAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ManySessionsFromOneAddress_StillHaveAnUpperLimit()
    {
        var session = await LoggedInAsync("198.51.100.2");
        var last = HttpStatusCode.OK;
        var requests = 0;
        for (; requests < 101 && last != HttpStatusCode.TooManyRequests; requests++)
        {
            session.UseCsrfCookie($"forged-{requests}");
            last = (await session.RefreshAsync()).StatusCode;
        }

        last.ShouldBe(HttpStatusCode.TooManyRequests);
        requests.ShouldBe(101);
    }

    [Fact]
    public async Task TheClientAddressOfTheTrustedProxy_PartitionsTheLoginLimit()
    {
        var userName = await SessionUsers.CreateAsync(factory.Services);
        await ExhaustLoginAsync(Client(Proxy, "198.51.100.3"), userName);

        using var owner = await Client(Proxy, "198.51.100.4").LoginAsync(userName, SecurityTestSupport.SyntheticPassword);

        owner.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnUntrustedConnection_CannotChooseItsAddress()
    {
        var userName = await SessionUsers.CreateAsync(factory.Services);
        await ExhaustLoginAsync(Client(Untrusted, "198.51.100.5"), userName);

        using var sameConnection = await Client(Untrusted, "198.51.100.6").LoginAsync(userName, SecurityTestSupport.SyntheticPassword);

        sameConnection.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    private static async Task ExhaustLoginAsync(SessionClient client, string userName)
    {
        for (var attempt = 1; attempt <= 10; attempt++)
            (await client.LoginAsync(userName, "Wrong@Pass1")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<SessionClient> LoggedInAsync(string address)
    {
        var session = Client(Proxy, address);
        await session.LoginOkAsync(await SessionUsers.CreateAsync(factory.Services));
        return session;
    }

    private SessionClient Client(string connection, string forwardedFor)
    {
        var session = SessionClient.Create(factory);
        session.Client.DefaultRequestHeaders.Add(ReverseProxyWebApplicationFactory.ConnectionHeader, connection);
        session.Client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
        return session;
    }
}

/// <summary>Policy-v1 limits, one trusted proxy network, and a test header that plays the TCP peer address.</summary>
public sealed class ReverseProxyWebApplicationFactory : CustomWebApplicationFactory<Program>
{
    public const string ConnectionHeader = "X-Test-Connection";

    protected override IReadOnlyDictionary<string, string?> AdditionalConfiguration { get; } = new Dictionary<string, string?>
    {
        ["SessionSettings:RateLimitPermitLimit"] = "10",
        ["ReverseProxySettings:KnownNetworks:0"] = "172.16.0.0/12"
    };

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddSingleton<IStartupFilter, ConnectionAddressFilter>();

    private sealed class ConnectionAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate proceed) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[ConnectionHeader], out var address))
                    context.Connection.RemoteIpAddress = address;
                return proceed(context);
            });
            next(app);
        };
    }
}
