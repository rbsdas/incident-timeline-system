using Anthropic;
using IncidentTimeline.Api;
using IncidentTimeline.Api.Authentication;
using IncidentTimeline.Api.Configuration;
using IncidentTimeline.Connectors.Mapping;
using IncidentTimeline.Connectors.MongoDb;
using IncidentTimeline.Connectors.Seq;
using IncidentTimeline.Connectors.Services;
using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Infrastructure;
using IncidentTimeline.Core.Services;
using IncidentTimeline.Ingestion.Configuration;
using IncidentTimeline.Ingestion.Repositories;
using IncidentTimeline.Ingestion.Services;
using IncidentTimeline.Normalization.Services;
using IncidentTimeline.Reconstruction.Configuration;
using IncidentTimeline.Reconstruction.Repositories;
using IncidentTimeline.Reconstruction.Services;
using IncidentTimeline.Sanitization.Configuration;
using IncidentTimeline.Sanitization.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Global exception handling — catches anything the controller's typed catches don't (raw
// MongoException, ArgumentException, etc.) and returns a generic 500 instead of leaking
// framework/default error output. AddProblemDetails() is required here even though it's
// unused directly — the parameterless app.UseExceptionHandler() throws at startup without
// it or an ExceptionHandlingPath/ExceptionHandler set, regardless of AddExceptionHandler<T>()
// (see dotnet/aspnetcore#50049).
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

// MongoDB
builder.Services.Configure<MongoDbSettings>(
    builder.Configuration.GetSection("MongoDb"));

builder.Services.AddSingleton<IMongoClient>(sp =>
{
    var settings = sp.GetRequiredService<IOptions<MongoDbSettings>>().Value;
    return new MongoClient(settings.ConnectionString);
});

builder.Services.AddSingleton<IMongoDatabase>(sp =>
{
    var client = sp.GetRequiredService<IMongoClient>();
    var settings = sp.GetRequiredService<IOptions<MongoDbSettings>>().Value;
    return client.GetDatabase(settings.DatabaseName);
});

builder.Services.AddSingleton<MongoDbIndexInitializer>();

// Normalization
builder.Services.AddSingleton<INormalizationService, NormalizationService>();

// Ingestion
builder.Services.Configure<IngestionSettings>(
    builder.Configuration.GetSection("Ingestion"));
builder.Services.AddSingleton<IEventRepository, MongoEventRepository>();
builder.Services.AddSingleton<IIngestionService, IngestionService>();

// Sanitization
builder.Services.AddSingleton<ISanitizationService, SanitizationService>();

// Incident context retrieval
builder.Services.Configure<StaticContextRetrieverSettings>(
    builder.Configuration.GetSection("StaticContextRetriever"));
builder.Services.AddSingleton<IIncidentContextRetriever, StaticIncidentContextRetriever>();

// AI (Anthropic)
builder.Services.Configure<AnthropicSettings>(
    builder.Configuration.GetSection("Anthropic"));
// Singleton, constructed once from the ApiKey resolved at startup — editing the
// Anthropic:ApiKey user-secret at runtime requires an app restart to take effect.
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<IOptions<AnthropicSettings>>().Value;
    return new AnthropicClient { ApiKey = settings.ApiKey };
});
builder.Services.AddSingleton<IAnthropicMessagesClient, AnthropicMessagesClient>();
builder.Services.AddSingleton<IIncidentAIService, AnthropicIncidentAIService>();

// Connectors
builder.Services.Configure<MongoConnectorSettings>(
    builder.Configuration.GetSection("MongoConnector"));
builder.Services.AddKeyedSingleton<IMongoDatabase>("connector-source", (sp, _) =>
{
    var settings = sp.GetRequiredService<IOptions<MongoConnectorSettings>>().Value;
    return new MongoClient(settings.ConnectionString).GetDatabase(settings.DatabaseName);
});
builder.Services.AddSingleton<IConnectorEventMapper, IdentityEventMapper>();
builder.Services.AddKeyedSingleton<IEventSourceConnector, MongoDbEventSourceConnector>("mongodb");

builder.Services.Configure<SeqConnectorSettings>(
    builder.Configuration.GetSection("SeqConnector"));
builder.Services.AddHttpClient<ISeqApiClient, SeqApiClient>()
    .ConfigureHttpClient((sp, client) =>
    {
        var settings = sp.GetRequiredService<IOptions<SeqConnectorSettings>>().Value;
        client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
    });
builder.Services.AddKeyedSingleton<IEventSourceConnector, SeqEventSourceConnector>("seq");

builder.Services.AddSingleton<IEventSourceConnectorResolver, EventSourceConnectorResolver>();

// Reconstruction
builder.Services.Configure<ConfidentModeGateSettings>(
    builder.Configuration.GetSection("ConfidentModeGate"));
builder.Services.AddSingleton<IEventQueryRepository, MongoEventQueryRepository>();
builder.Services.AddSingleton<IIncidentRepository, MongoIncidentRepository>();
builder.Services.AddSingleton<IReconstructionService, ReconstructionService>();
builder.Services.AddSingleton<IPullReconstructionService, PullReconstructionService>();

// API key authentication
builder.Services.Configure<ApiKeySettings>(builder.Configuration.GetSection("ApiKey"));
builder.Services
    .AddAuthentication(ApiKeyAuthenticationDefaults.AuthenticationScheme)
    .AddScheme<ApiKeyAuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
        ApiKeyAuthenticationDefaults.AuthenticationScheme, _ => { });
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder(ApiKeyAuthenticationDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser()
        .Build();
});

var app = builder.Build();

app.UseExceptionHandler();

// Ensure MongoDB indexes on startup
var indexInitializer = app.Services.GetRequiredService<MongoDbIndexInitializer>();
await indexInitializer.InitializeAsync();

// Non-fatal: a blank key is a legitimate state (e.g. local dev without one), so this only warns —
// AI failures must never block reconstruction.
var anthropicSettings = app.Services.GetRequiredService<IOptions<AnthropicSettings>>().Value;
if (string.IsNullOrWhiteSpace(anthropicSettings.ApiKey))
{
    app.Logger.LogWarning("Anthropic:ApiKey is not configured — AI analysis will return AIMode.Unavailable for every reconstruct call.");
}

// Fatal, unlike the Anthropic check above: an unconfigured API key means the auth gate is
// silently disabled, not degraded — there is no safe fallback mode for auth being off.
var apiKeySettings = app.Services.GetRequiredService<IOptions<ApiKeySettings>>().Value;
if (string.IsNullOrWhiteSpace(apiKeySettings.Key))
{
    throw new InvalidOperationException(
        "ApiKey:Key must be configured (user-secrets in Development, ApiKey__Key env var otherwise) — the API cannot start without it.");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
