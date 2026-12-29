using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using OnePieceMap.Api.Conventions;
using OnePieceMap.Api.Middleware;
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

builder.Services.AddRouting(options => options.LowercaseUrls = true);

builder.Services.AddControllers(options =>
{
    options.Conventions.Add(new RoutePrefixConvention("api/v1"));

    // Fechada por padrão, e não por ambiente: a produção também roda como Development (README).
    // Quem precisa escrever (dev local, testes) liga com Api__WritesEnabled=true.
    if (!builder.Configuration.GetValue("Api:WritesEnabled", defaultValue: false))
    {
        options.Conventions.Add(new ReadOnlyConvention());
    }
});

builder.Services.AddValidatorsFromAssemblyContaining<Program>();

builder.Services.AddExceptionHandler<AppExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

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
            .AllowAnyMethod();
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();

    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    var seedDirectory = Path.Combine(AppContext.BaseDirectory, "OnePieceMap.Infrastructure", "Seed");
    await new SeedRunner(db).RunAsync(seedDirectory);
}

app.UseExceptionHandler();

// Honra X-Forwarded-Proto de um proxy reverso na frente (Railway, Traefik em cluster
// k8s) — sem isso, UseHttpsRedirection abaixo vê todo request como http mesmo quando o
// proxy já terminou TLS, e tenta redirecionar de novo.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
});

// /health não depende de nada além do processo estar de pé (liveness). /ready roda os
// health checks marcados "ready" (hoje só o banco) — ver DatabaseHealthCheck.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

// Nome/ambiente/versão vêm de configuração (env vars App__Name / App__Env / App__Version)
// para dar pra inspecionar qual imagem está no ar sem precisar de acesso ao cluster.
app.MapGet("/version", (IConfiguration config) => Results.Ok(new
{
    name = config["App:Name"] ?? "one-map-interactive-api",
    env = config["App:Env"] ?? app.Environment.EnvironmentName,
    version = config["App:Version"] ?? "dev",
}));

// Desligável via Https__RedirectEnabled=false — deployments sem TLS em lugar nenhum da
// cadeia (ex.: cluster k8s acadêmico atrás de Ingress só-http) não têm para onde
// redirecionar. Default `true` preserva o comportamento de hoje em todo o resto.
if (app.Configuration.GetValue("Https:RedirectEnabled", defaultValue: true))
{
    app.UseHttpsRedirection();
}

app.UseCors("Frontend");

app.MapControllers();

app.Run();

// Exposed for WebApplicationFactory<Program> in integration tests.
public partial class Program;
