using IncidentTimeline.Api;
using IncidentTimeline.Connectors.Mapping;
using IncidentTimeline.Connectors.MongoDb;
using IncidentTimeline.Connectors.Services;
using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Infrastructure;
using IncidentTimeline.Core.Services;
using IncidentTimeline.Ingestion.Configuration;
using IncidentTimeline.Ingestion.Repositories;
using IncidentTimeline.Ingestion.Services;
using IncidentTimeline.Normalization.Services;
using IncidentTimeline.Reconstruction.Repositories;
using IncidentTimeline.Reconstruction.Services;
using IncidentTimeline.Sanitization.Services;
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
builder.Services.AddSingleton<ISanitizationService, SanitizationServiceStub>();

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
builder.Services.AddSingleton<IEventSourceConnectorResolver, EventSourceConnectorResolver>();

// Reconstruction
builder.Services.AddSingleton<IEventQueryRepository, MongoEventQueryRepository>();
builder.Services.AddSingleton<IIncidentRepository, MongoIncidentRepository>();
builder.Services.AddSingleton<IReconstructionService, ReconstructionService>();
builder.Services.AddSingleton<IPullReconstructionService, PullReconstructionService>();

var app = builder.Build();

app.UseExceptionHandler();

// Ensure MongoDB indexes on startup
var indexInitializer = app.Services.GetRequiredService<MongoDbIndexInitializer>();
await indexInitializer.InitializeAsync();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();
