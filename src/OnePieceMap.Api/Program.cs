using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnePieceMap.Api.Conventions;
using OnePieceMap.Api.Middleware;
using OnePieceMap.Api.Resilience;
using OnePieceMap.Application.Common.Resilience;
using OnePieceMap.Application.Features.ArcIslands;
using OnePieceMap.Application.Features.Arcs;
using OnePieceMap.Application.Features.CharacterVersions;
using OnePieceMap.Application.Features.Characters;
using OnePieceMap.Application.Features.EventParticipants;
using OnePieceMap.Application.Features.Events;
using OnePieceMap.Application.Features.Factions;
using OnePieceMap.Application.Features.Islands;
using OnePieceMap.Application.Features.Sagas;
using OnePieceMap.Application.Features.Wiki;
using OnePieceMap.Infrastructure.Data;
using OnePieceMap.Infrastructure.HealthChecks;
using OnePieceMap.Infrastructure.Seed;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 1_048_576;
});

// Writes are closed unless turned on, whatever the environment: there's no login yet (see README).
// Read once, and only when the options below are built, so configuration added during Build() (tests) counts.
var writesEnabled = new Lazy<bool>(() => builder.Configuration.GetValue("Api:WritesEnabled", defaultValue: false));

builder.Services.AddRouting(options => options.LowercaseUrls = true);

builder.Services.AddControllers(options =>
{
    options.Conventions.Add(new RoutePrefixConvention("api/v1"));
    options.Conventions.Add(new DefaultReadRateLimitingConvention());

    // Quem precisa escrever (dev local, testes) liga com Api__WritesEnabled=true.
    if (!writesEnabled.Value)
    {
        options.Conventions.Add(new ReadOnlyConvention());
    }
});

builder.Services.AddValidatorsFromAssemblyContaining<Program>();

builder.Services.AddExceptionHandler<AppExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddApiResilience(builder.Configuration);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DatabaseReadinessCache>();
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.AddScoped<SagaService>();
builder.Services.AddScoped<ArcService>();
builder.Services.AddScoped<IslandService>();
builder.Services.AddScoped<ArcIslandService>();
builder.Services.AddScoped<CharacterService>();
builder.Services.AddScoped<FactionService>();
builder.Services.AddScoped<CharacterVersionService>();
builder.Services.AddScoped<EventService>();
builder.Services.AddScoped<EventParticipantService>();
builder.Services.AddScoped<WikiService>();

var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        policy.WithOrigins(corsOrigins)
            .AllowAnyHeader()
            .WithExposedHeaders("Retry-After");

        if (writesEnabled.Value)
        {
            policy.AllowAnyMethod();
        }
        else
        {
            policy.WithMethods("GET");
        }
    });
});

var app = builder.Build();

// Each has its own switch, so a deployment can run as Production and still migrate and seed. Left unset, both
// follow the environment.
var migrateAndSeed = app.Configuration.GetValue<bool?>("Database:MigrateAndSeedOnStartup") ?? app.Environment.IsDevelopment();
var openApiEnabled = app.Configuration.GetValue<bool?>("OpenApi:Enabled") ?? app.Environment.IsDevelopment();

if (openApiEnabled)
{
    app.MapOpenApi().RequireRateLimiting(ResiliencePolicies.WikiBoot);
    app.MapScalarApiReference().RequireRateLimiting(ResiliencePolicies.WikiBoot);
}

if (migrateAndSeed)
{
    // The only step that writes, so it can have a user of its own and leave the one that serves requests with nothing
    // but SELECT (see README). Never registered in DI: this context is gone before the first request.
    var migrationConnectionString = app.Configuration.GetConnectionString("MigrationConnection")
        ?? app.Configuration.GetConnectionString("DefaultConnection");
    var migrationOptions = new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(migrationConnectionString)
        // Outside DI it would have no logger, and the deploy's log wouldn't tell which migrations ran.
        .UseLoggerFactory(app.Services.GetRequiredService<ILoggerFactory>())
        .Options;

    await using (var migrationDb = new AppDbContext(migrationOptions))
    {
        await migrationDb.Database.MigrateAsync();

        var seedDirectory = Path.Combine(AppContext.BaseDirectory, "OnePieceMap.Infrastructure", "Seed");
        await new SeedRunner(migrationDb).RunAsync(seedDirectory);
    }

    using var scope = app.Services.CreateScope();
    var wikiPipeline = scope.ServiceProvider.GetRequiredService<IWikiReadPipeline>();
    await wikiPipeline.InvalidateByTagAsync(ResiliencePolicies.WikiCacheTag);
}

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler();

// Honra X-Forwarded-For/X-Forwarded-Proto de um proxy reverso na frente (Railway, Cloudflare,
// Traefik) — configurado em AddApiResilience (ForwardLimit = 1 por padrão).
app.UseForwardedHeaders();

// Desligável via Https__RedirectEnabled=false — deployments sem TLS em lugar nenhum da
// cadeia (ex.: cluster k8s acadêmico atrás de Ingress só-http) não têm para onde
// redirecionar. Default `true` preserva o comportamento de hoje em todo o resto.
if (app.Configuration.GetValue("Https:RedirectEnabled", defaultValue: true))
{
    app.UseHttpsRedirection();
}

// UseCors antes de UseRateLimiter para que respostas 429 levem CORS + Retry-After exposto.
app.UseCors("Frontend");
app.UseApiResilience();

// /health não depende de nada além do processo estar de pé (liveness). /ready roda os
// health checks marcados "ready" (hoje só o banco) — ver DatabaseHealthCheck.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false })
    .DisableRateLimiting();
app.MapHealthChecks("/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .DisableRateLimiting();

// Nome/ambiente/versão vêm de configuração (env vars App__Name / App__Env / App__Version)
// para dar pra inspecionar qual imagem está no ar sem precisar de acesso ao cluster.
app.MapGet("/version", (IConfiguration config) => Results.Ok(new
{
    name = config["App:Name"] ?? "one-map-interactive-api",
    env = config["App:Env"] ?? app.Environment.EnvironmentName,
    version = config["App:Version"] ?? "dev",
})).DisableRateLimiting();

app.MapControllers();

app.Run();

// Exposed for WebApplicationFactory<Program> in integration tests.
public partial class Program;
