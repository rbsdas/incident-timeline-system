using IncidentTimeline.Core.Configuration;
using IncidentTimeline.Core.Infrastructure;
using IncidentTimeline.Core.Services;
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
builder.Services.AddSingleton<IEventRepository, MongoEventRepository>();
builder.Services.AddSingleton<IIngestionService, IngestionService>();

// Sanitization
builder.Services.AddSingleton<ISanitizationService, SanitizationServiceStub>();

// Reconstruction
builder.Services.AddSingleton<IEventQueryRepository, MongoEventQueryRepository>();
builder.Services.AddSingleton<IIncidentRepository, MongoIncidentRepository>();
builder.Services.AddSingleton<IReconstructionService, ReconstructionService>();

var app = builder.Build();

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
