using Lupira.Auth.Service.AspNetCore;

namespace GptApi.Auth;

/// <summary>Third-party OpenAI clients and Lupira services both send <c>Authorization: Bearer</c>: a JWT goes to the
/// service bearer, anything else is an API key.</summary>
public static class GatewayAuthentication
{
    public const string SchemeName = "Gateway";

    public const string PolicyName = "Gateway";

    private const string BearerPrefix = "Bearer ";

    public static string Select(HttpContext context, ServiceAuthOptions serviceAuth) =>
        serviceAuth.IsConfigured && IsJwt(context.Request.Headers.Authorization.ToString())
            ? ServiceAuthOptions.JwtSchemeName
            : ApiKeyAuthOptions.SchemeName;

    private static bool IsJwt(string authorization) =>
        authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
        && authorization.AsSpan(BearerPrefix.Length).Trim().Count('.') == 2;
}
