using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace OnePieceMap.Tests.Integration;

// Spins up a real Postgres container so integration tests exercise the actual jsonb
// Translations mapping and EF migrations, not just an approximation. Shared across the
// whole collection (see ApiCollection) so the container only starts/stops once.
public class ApiFactoryFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    private WebApplicationFactory<Program>? factory;

    private WebApplicationFactory<Program>? publicFactory;

    public HttpClient CreateClient() => factory!.CreateClient();

    public string ConnectionString => postgres.GetConnectionString();

    // The API as it goes public: nothing about writes is configured, like in production.
    public WebApplicationFactory<Program> PublicApi => publicFactory ??= CreateFactory([]);

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();

        factory = CreateFactory(new() { ["Api:WritesEnabled"] = "true" });
    }

    public async Task DisposeAsync()
    {
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }

        if (publicFactory is not null)
        {
            await publicFactory.DisposeAsync();
        }

        await postgres.DisposeAsync();
    }

    // An API of the test's own, for settings or services the shared ones don't have. Whoever asks disposes of it.
    public WebApplicationFactory<Program> CreateCustomFactory(
        Dictionary<string, string?> settings,
        Action<IServiceCollection>? configureServices = null,
        string environment = "Development") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var merged = new Dictionary<string, string?>(settings);
                merged.TryAdd("ConnectionStrings:DefaultConnection", ConnectionString);
                merged.TryAdd("Cors:AllowedOrigins:0", "http://localhost:3000");
                config.AddInMemoryCollection(merged);
            });

            if (configureServices is not null)
            {
                builder.ConfigureTestServices(configureServices);
            }
        });

    private WebApplicationFactory<Program> CreateFactory(Dictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            // Development triggers Program.cs's own migrate + seed on startup, so
            // tests reuse the exact same startup path production runs through.
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                settings["ConnectionStrings:DefaultConnection"] = postgres.GetConnectionString();
                config.AddInMemoryCollection(settings);
            });
        });
}

[CollectionDefinition("Api")]
public class ApiCollection : ICollectionFixture<ApiFactoryFixture>;
