using System.Net;
using System.Net.Http.Headers;
using Lupira.Auth.Service.AspNetCore;
using Lupira.Testing.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace GptApi.IntegrationTests;

/// <summary>Lupira services authenticate with Authentik client-credentials tokens from an allowlisted client;
/// third-party OpenAI clients keep their API keys. Both arrive as <c>Authorization: Bearer</c>.</summary>
public sealed class GatewayAuthTests
{
    private const string Audience = "lupira-gpt";
    private const string ThirdPartyKey = "third-party-key";

    private static WebApplicationFactory<Program> Factory(bool serviceAuth = true) =>
        new GptApiTestFactory().WithWebHostBuilder(b =>
        {
            b.UseSetting("Auth:ApiKeys:0:Key", ThirdPartyKey).UseSetting("Auth:ApiKeys:0:Name", "third-party");
            if (!serviceAuth) return;
            b.UseSetting("Auth:Service:Authority", TestJwt.Issuer)
                .UseSetting("Auth:Service:Audience", Audience)
                .UseSetting("Auth:Service:AllowedClients:0", "lupira-comms-api-svc")
                .ConfigureTestServices(s => s.AddTestJwtValidation(ServiceAuthOptions.JwtSchemeName));
        });

    private static async Task<HttpStatusCode> GetModelsAsync(WebApplicationFactory<Program> factory, string bearer)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return (await client.GetAsync("/v1/models")).StatusCode;
    }

    [Fact]
    public async Task An_allowlisted_service_token_passes_the_gate()
    {
        using var factory = Factory();

        var status = await GetModelsAsync(factory, TestJwt.Mint(Audience, "lupira-comms-api-svc"));

        Assert.NotEqual(HttpStatusCode.Unauthorized, status);
        Assert.NotEqual(HttpStatusCode.Forbidden, status);
    }

    [Theory]
    [InlineData(Audience, "lupira-photo-api-svc")]
    [InlineData("lupira-tts", "lupira-comms-api-svc")]
    public async Task A_token_from_an_unlisted_client_or_for_another_audience_is_401(string audience, string azp)
    {
        using var factory = Factory();

        Assert.Equal(HttpStatusCode.Unauthorized, await GetModelsAsync(factory, TestJwt.Mint(audience, azp)));
    }

    [Fact]
    public async Task A_third_party_api_key_passes_the_gate()
    {
        using var factory = Factory();

        var status = await GetModelsAsync(factory, ThirdPartyKey);

        Assert.NotEqual(HttpStatusCode.Unauthorized, status);
        Assert.NotEqual(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task An_unknown_key_is_401()
    {
        using var factory = Factory();

        Assert.Equal(HttpStatusCode.Unauthorized, await GetModelsAsync(factory, "not-a-key"));
    }

    [Fact]
    public async Task Without_service_auth_configured_a_jwt_is_401()
    {
        using var factory = Factory(serviceAuth: false);

        Assert.Equal(HttpStatusCode.Unauthorized, await GetModelsAsync(factory, TestJwt.Mint(Audience, "lupira-comms-api-svc")));
    }
}
