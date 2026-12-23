using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Shouldly;
using Template.Application.Security;
using Template.Functional.Tests.Common;
using Template.Functional.Tests.Security;

namespace Template.Functional.Tests.ApiEndpoints;

/// <summary>
/// Input that PostgreSQL cannot store (NUL, incomplete surrogate pairs) and pages far beyond the data are client input,
/// never a server error; every v2 error carries the <c>application/problem+json</c> media type.
/// </summary>
public sealed class InvalidTextAndPagingFunctionalTests(CustomWebApplicationFactory<Program> factory) : IClassFixture<CustomWebApplicationFactory<Program>>
{
    [Theory]
    [InlineData("/api/v2/departments?q=%00")]
    [InlineData("/api/v2/purchase-requisitions?q=abc%00def")]
    [InlineData("/api/v2/departments?%00=a")]
    public async Task ANullCharacterInTheQuery_Is400(string url)
    {
        using var response = await (await AdministratorAsync()).SendWithBearerAsync(HttpMethod.Get, url);

        await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest, "validation");
    }

    [Theory]
    [InlineData("\\u0000")]
    [InlineData("\\ud800")]
    public async Task TextThatCannotBeStored_InAJsonBody_Is400(string escaped)
    {
        var session = await AdministratorAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v2/departments")
        {
            Content = new StringContent($$"""{"code":"T1","name":"abc{{escaped}}def"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await session.Client.SendAsync(request);

        await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest, "validation");
    }

    [Theory]
    [InlineData("/api/v2/departments?page=999999999")]
    [InlineData("/api/v2/departments?page=2147483647&pageSize=100")]
    public async Task APageBeyondTheData_IsEmpty(string url)
    {
        using var response = await (await AdministratorAsync()).SendWithBearerAsync(HttpMethod.Get, url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SessionClient.ReadJsonAsync(response)).GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task ABusinessError_IsProblemJson_EvenWhenTheControllerProducesJson()
    {
        using var response = await (await AdministratorAsync()).SendWithBearerAsync(HttpMethod.Get, $"/api/v2/departments/{Guid.NewGuid()}");

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound, "not-found");
    }

    private static async Task ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await SessionClient.ReadJsonAsync(response)).GetProperty("code").GetString().ShouldBe(code);
    }

    private async Task<SessionClient> AdministratorAsync()
    {
        var session = SessionClient.Create(factory);
        await session.LoginOkAsync(await SessionUsers.CreateAsync(factory.Services, SeededRoles.Administrator));
        return session;
    }
}
