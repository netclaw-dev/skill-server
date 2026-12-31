// -----------------------------------------------------------------------
// <copyright file="Program.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Dapper;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.ML.OnnxRuntime;
using SkillGuard;
using SkillServer;
using SkillServer.Data;
using SkillServer.Models;
using SkillServer.Services;

[module: DapperAot]
[module: TypeHandler(typeof(DateTimeOffset), typeof(DateTimeOffsetHandler))]

var builder = WebApplication.CreateBuilder(args);

// Configure JSON serialization (AOT-compatible)
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, SkillServerJsonContext.Default);
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, PluginAdminContext.Default);
});

// Add OpenAPI
builder.Services.AddOpenApi();

// Add services
builder.Services.AddSingleton<DatabaseInitializer>();
builder.Services.AddSingleton<BlobStorage>();
builder.Services.AddSingleton<SkillRepository>();
builder.Services.AddSingleton<PluginRevisionRepository>();
builder.Services.AddPluginSources();
builder.Services.AddSingleton<PluginProjection>();
builder.Services.AddSingleton<PluginPublication>();
builder.Services.AddSingleton<IPluginAutoPublisher>(sp => sp.GetRequiredService<PluginPublication>());
builder.Services.AddSingleton<SubAgentRepository>();
builder.Services.AddSingleton<ApiKeyRepository>();
builder.Services.AddSingleton<IndexGenerator>();
builder.Services.AddSingleton<NativeManifestGenerator>();
builder.Services.AddSingleton<ISkillScanner>(_ =>
{
    OrtEnv.Instance().DisableTelemetryEvents();
    return new SkillGuardScanner();
});
builder.Services.AddSingleton(UploadScanner.Create);
builder.Services.AddSingleton<SkillUploadService>();
builder.Services.AddSingleton<SubAgentUploadService>();
builder.Services.AddSingleton<SkillArchiveBackfillService>();
builder.Services.AddSingleton<ApiKeyService>();
builder.Services.AddSingleton<SeedDataService>();

var app = builder.Build();

// Verify the bundled model before migrating the database when scanning is enabled.
app.Services.GetRequiredService<UploadScanner>();

// Initialize database
var dbInitializer = app.Services.GetRequiredService<DatabaseInitializer>();
await dbInitializer.InitializeAsync();

var archiveBackfillService = app.Services.GetRequiredService<SkillArchiveBackfillService>();
await archiveBackfillService.BackfillAsync();

// Seed skills and sub-agents from files
var seedService = app.Services.GetRequiredService<SeedDataService>();
await seedService.SeedAsync();

// Seed API key from environment variable
var apiKeyService = app.Services.GetRequiredService<ApiKeyService>();
await apiKeyService.SeedFromEnvironmentAsync();

// Configure pipeline
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Map API endpoints (must be before fallback and static files)
app.MapSkillServerEndpoints();
app.MapPluginFeed();
await app.MapPluginStagingAsync();
await app.MapPluginSourcesAsync();

app.UseDefaultFiles();
app.UseStaticFiles();

// Serve CSR gallery shells for deep links.
app.MapFallbackToFile("/skills/{*path:nonfile}", "skills/index.html");
app.MapFallbackToFile("/subagents/{*path:nonfile}", "subagents/index.html");
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
