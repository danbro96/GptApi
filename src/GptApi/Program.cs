using System.Text.Json;
using System.Text.Json.Serialization;
using GptApi.Auth;
using GptApi.Dependencies;
using GptApi.Endpoints;
using GptApi.Handlers;
using GptApi.Services;
using Lupira.Auth.Service.AspNetCore;
using Lupira.Depz;
using Lupira.Hosting.Defaults;
using Lupira.Hosting.Health;
using Lupira.Hosting.Observability;
using Lupira.Hosting.OpenApi;
using Lupira.Hosting.Problems;
using Lupira.Hosting.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<LlamaOptions>(builder.Configuration.GetSection("Llama"));

builder.Services.AddMemoryCache();

// One HttpClient per worker backend (PC GPU, NAS A380, NAS CPU). LlamaRouter resolves a
// request's model to a backend and runs the call with transport-level failover.
var llamaOptions = builder.Configuration.GetSection("Llama").Get<LlamaOptions>() ?? new LlamaOptions();
foreach (var backend in llamaOptions.EffectiveBackends())
{
    builder.Services.AddHttpClient(LlamaRouter.ClientName(backend.Name), http =>
    {
        http.BaseAddress = new Uri(backend.Url);
        http.Timeout = TimeSpan.FromSeconds(llamaOptions.RequestTimeoutSeconds);
    });
}

builder.Services.AddSingleton<LlamaRouter>();

// Non-gating dependency probe (/depz): edges derive from the backends above.
builder.Services.AddLupiraDepz(o =>
{
    builder.Configuration.GetSection(DepzOptions.SectionName).Bind(o);
    o.ServiceName = "gpt-api";
    o.MeterName = "GptApi.Depz";
    o.MetricPrefix = "gpt";
});
builder.Services.AddLupiraDepzTargets(DependencyTargets.From(llamaOptions));
builder.Services.AddSingleton<ModelAliasResolver>();

builder.Services.AddScoped<ChatHandler>();
builder.Services.AddScoped<ModelsHandler>();
builder.Services.AddScoped<EmbeddingsHandler>();
builder.Services.AddScoped<RerankHandler>();

builder.Services.AddLupiraHealth().AddReadyCheck<WorkerHealthCheck>("worker");

var serviceAuth = builder.Configuration.GetSection(ServiceAuthOptions.SectionName).Get<ServiceAuthOptions>() ?? new();
builder.Services
    .AddAuthentication(GatewayAuthentication.SchemeName)
    .AddLupiraServiceAuth(serviceAuth)
    .AddScheme<ApiKeyAuthOptions, ApiKeyAuthenticationHandler>(
        ApiKeyAuthOptions.SchemeName,
        opts => builder.Configuration.GetSection("Auth").Bind(opts))
    .AddPolicyScheme(GatewayAuthentication.SchemeName, null, o =>
        o.ForwardDefaultSelector = ctx => GatewayAuthentication.Select(ctx, serviceAuth));
builder.Services.AddAuthorization(o => o.AddPolicy(GatewayAuthentication.PolicyName, p => p
    .AddAuthenticationSchemes(GatewayAuthentication.SchemeName, ServiceAuthHandler.SchemeName)
    .RequireAuthenticatedUser()));

builder.Services.AddLupiraRateLimiter(builder.Configuration, defaultRequestsPerMinute: 30);

var allowedOrigins = builder.Configuration.GetSection("Auth:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
if (allowedOrigins.Length > 0)
{
    builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
        p.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));
}

builder.AddLupiraDefaults(o =>
{
    o.StrictNumbers = false;
    o.CaseInsensitiveProperties = true;
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
});
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    // Ahead of the platform's PascalCase enum converter: the OpenAI wire contract is snake_case throughout.
    o.SerializerOptions.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
});

// Chat contexts can carry a few thousand tokens of system prompt + conversation history,
// but rarely exceed 1 MiB of JSON. 4 MiB leaves comfortable headroom.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 4 * 1024 * 1024);

builder.Services.AddLupiraProblems();

builder.Services.AddOpenApi("v1", options => options.AddLupiraConventions(o =>
{
    o.Title = "GptApi";
    o.Description =
        "Self-hosted, OpenAI-compatible LLM API powered by llama.cpp. " +
        "Drop-in replacement for `api.openai.com/v1/*` for any client that " +
        "supports a configurable base URL.";
    o.Security = ApiSecurity.Bearer(
        "Send `Authorization: Bearer <token>`: an Authentik client-credentials token for Lupira services, " +
        "or an API key for third-party OpenAI-compatible clients.");
}));

builder.AddLupiraTelemetry("gpt-api");

var app = builder.Build();

app.UseLupiraDefaults();
if (allowedOrigins.Length > 0) app.UseCors();
app.UseExceptionHandler();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapLupiraOpenApi(o => o.Title = "GptApi");
app.MapLupiraHealth();
app.MapDepz();
app.MapModelsEndpoint().RequireAuthorization(GatewayAuthentication.PolicyName);
app.MapChatCompletions().RequireAuthorization(GatewayAuthentication.PolicyName);
app.MapCompletions().RequireAuthorization(GatewayAuthentication.PolicyName);
app.MapEmbeddings().RequireAuthorization(GatewayAuthentication.PolicyName);
app.MapRerank().RequireAuthorization(GatewayAuthentication.PolicyName);

app.Run();

// Exposed for WebApplicationFactory<Program> in the integration tests.
public partial class Program;
