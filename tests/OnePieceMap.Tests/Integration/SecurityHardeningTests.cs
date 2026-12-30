using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using OnePieceMap.Application.Features.Wiki;
using OnePieceMap.Domain.Entities;
using OnePieceMap.Infrastructure.Data;

namespace OnePieceMap.Tests.Integration;

// What a stranger can do to a public API that has no login.
[Collection("Api")]
public class SecurityHardeningTests(ApiFactoryFixture fixture)
{
    private WebApplicationFactory<Program> CreateFactoryWith(IInterceptor interceptor, Dictionary<string, string?>? settings = null) =>
        fixture.CreateCustomFactory(settings ?? [], services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(fixture.ConnectionString).AddInterceptors(interceptor));
        });

    [Fact]
    public async Task Ready_ABurstOfRequests_ConnectsToTheDatabaseOnce()
    {
        var connections = new ConnectionCounter();
        await using var factory = CreateFactoryWith(connections);
        var client = factory.CreateClient();
        connections.Reset();

        var burst = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => client.GetAsync("/ready")));
        var after = await client.GetAsync("/ready");

        Assert.All([.. burst, after], response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, connections.Count);
    }

    [Fact]
    public async Task UnknownLocales_ShareTheEnglishCacheEntry()
    {
        var queries = new FaultingDbInterceptor();
        await using var factory = CreateFactoryWith(queries);
        var client = factory.CreateClient();
        queries.ResetCount();

        var english = await client.GetStringAsync("/api/v1/wiki/sagas");
        var queriesForOneRead = queries.CommandCount;
        Assert.True(queriesForOneRead > 0);

        foreach (var locale in new[] { "evil-xyz", "evil-abc", "EN", "", new string('x', 2000) })
        {
            Assert.Equal(english, await client.GetStringAsync($"/api/v1/wiki/sagas?locale={locale}"));
        }

        Assert.Equal(queriesForOneRead, queries.CommandCount);

        // The one that does exist still has an entry of its own.
        Assert.NotEqual(english, await client.GetStringAsync("/api/v1/wiki/sagas?locale=pt"));
        Assert.True(queries.CommandCount > queriesForOneRead);
    }

    [Fact]
    public async Task ImpossibleSlugs_Return404WithoutQueryingTheDatabase()
    {
        var queries = new FaultingDbInterceptor();
        await using var factory = CreateFactoryWith(queries);
        var client = factory.CreateClient();
        queries.ResetCount();

        foreach (var kind in new[] { "islands", "characters", "arcs", "sagas" })
        {
            foreach (var slug in new[] { new string('a', 129), "Dawn-Island", "dawn_island", "dawn%20island", "dawn%27--" })
            {
                var response = await client.GetAsync($"/api/v1/wiki/{kind}/{slug}/details?arcId=1");
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }

        Assert.Equal(0, queries.CommandCount);

        // Possible, only not there: this one has to ask.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/wiki/islands/nowhere/details?arcId=1")).StatusCode);
        Assert.True(queries.CommandCount > 0);
    }

    [Fact]
    public async Task IslandDetails_TakeTheSameQueriesHoweverManyCharactersThereAre()
    {
        var queries = new FaultingDbInterceptor();
        await using var factory = CreateFactoryWith(queries, new() { ["Cache:Enabled"] = "false" });
        var client = factory.CreateClient();
        var (islandId, arcId, characters) = await FindTheMostCrowdedIslandAsync();
        Assert.True(characters >= 5);
        queries.ResetCount();

        var details = await client.GetFromJsonAsync<IslandDetailsDto>($"/api/v1/wiki/islands/{islandId}/details?arcId={arcId}");

        Assert.Equal(characters, details!.Characters.Count());
        // Island, active arc, visits, events, participations and character versions.
        Assert.Equal(6, queries.CommandCount);
    }

    [Fact]
    public async Task KnownErrors_AskedForAsHtml_KeepTheirStatusAndTellNothingAboutTheCode()
    {
        var client = fixture.PublicApi.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/islands/nowhere/details?arcId=1");
        request.Headers.Add("Accept", "text/html");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain("WikiService", body);
    }

    [Theory]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/api/v1/wiki/map", HttpStatusCode.OK)]
    // Through the exception handler, which clears the headers set before it.
    [InlineData("/api/v1/wiki/islands/nowhere/details?arcId=1", HttpStatusCode.NotFound)]
    public async Task EveryResponse_HasTheSecurityHeaders(string path, HttpStatusCode expected)
    {
        var response = await fixture.PublicApi.CreateClient().GetAsync(path);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Theory]
    [InlineData(false, "GET", true)]
    [InlineData(false, "POST", false)]
    [InlineData(false, "PUT", false)]
    [InlineData(false, "DELETE", false)]
    [InlineData(true, "POST", true)]
    public async Task CorsPreflight_AllowsWriteMethodsOnlyWhenWritesAreEnabled(bool writesEnabled, string method, bool allowed)
    {
        await using var factory = fixture.CreateCustomFactory(new() { ["Api:WritesEnabled"] = writesEnabled.ToString() });
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/sagas");
        request.Headers.Add("Origin", "http://localhost:3000");
        request.Headers.Add("Access-Control-Request-Method", method);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("http://localhost:3000", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var methods = response.Headers.GetValues("Access-Control-Allow-Methods").SelectMany(value => value.Split(','));
        Assert.Equal(allowed, methods.Contains(method));
    }

    [Fact]
    public async Task OpenApi_CanBeTurnedOff()
    {
        await using var factory = fixture.CreateCustomFactory(new() { ["OpenApi:Enabled"] = "false" });
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/scalar/v1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/wiki/map")).StatusCode);
    }

    [Fact]
    public async Task OpenApi_IsRateLimited()
    {
        await using var factory = fixture.CreateCustomFactory(new() { ["RateLimiting:WikiBoot:PermitLimit"] = "1" });
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/openapi/v1.json")).StatusCode);
    }

    // On an empty database, like a first deploy.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Production_MigratesAndSeedsOnlyWhenTold(bool migrateAndSeed)
    {
        var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Database = $"first_deploy_{migrateAndSeed}".ToLowerInvariant(),
        };
        var settings = new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = connection.ConnectionString };
        if (migrateAndSeed)
        {
            settings["Database:MigrateAndSeedOnStartup"] = "true";
        }

        await using var factory = fixture.CreateCustomFactory(settings, environment: "Production");
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        // Nobody created the database, so there's nothing to connect to.
        Assert.Equal(
            migrateAndSeed ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable,
            (await client.GetAsync("/ready")).StatusCode);
        if (migrateAndSeed)
        {
            Assert.NotEmpty((await client.GetFromJsonAsync<List<WikiMapItemDto>>("/api/v1/wiki/map"))!);
        }
    }

    // The setup the README asks of production: one user migrates and seeds, another one serves, and that one can't
    // write even if the code lets it.
    [Fact]
    public async Task Production_ServesTheWikiWithAUserThatPostgresOnlyLetsRead()
    {
        const string role = "onepiecemap_reader_test";
        var reader = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Username = role,
            Password = RandomNumberGenerator.GetHexString(32),
        };

        try
        {
            await CreateReadOnlyRoleAsync(role, reader.Password, reader.Database!);

            await using var factory = fixture.CreateCustomFactory(
                new()
                {
                    ["Database:MigrateAndSeedOnStartup"] = "true",
                    ["ConnectionStrings:MigrationConnection"] = fixture.ConnectionString,
                    ["ConnectionStrings:DefaultConnection"] = reader.ConnectionString,
                },
                environment: "Production");

            // Starts the API. The reader couldn't have migrated nor seeded, so this only works through the other user.
            var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ready")).StatusCode);

            // GetFromJsonAsync throws on anything but a success.
            Assert.NotEmpty((await client.GetFromJsonAsync<List<WikiMapItemDto>>("/api/v1/wiki/map"))!);
            Assert.NotEmpty((await client.GetFromJsonAsync<List<WikiSagaDto>>("/api/v1/wiki/sagas"))!);
            var lastArc = (await client.GetFromJsonAsync<List<WikiArcDto>>("/api/v1/wiki/arcs"))!.MaxBy(a => a.GlobalOrder)!;

            var (islandSlug, characterSlug) = await FindAnIslandAndSomeoneOnItAsync();
            var island = await client.GetFromJsonAsync<IslandDetailsDto>($"/api/v1/wiki/islands/{islandSlug}/details?arcId={lastArc.Id}");
            Assert.Contains(island!.Characters, c => c.Slug == characterSlug);
            var character = await client.GetFromJsonAsync<CharacterDetailsDto>(
                $"/api/v1/wiki/characters/{characterSlug}/details?arcId={lastArc.Id}");
            Assert.NotEmpty(character!.Versions);

            // The very context the requests get.
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(role, await db.Database.SqlQueryRaw<string>("""SELECT current_user::text AS "Value" """).SingleAsync());
            var sagas = await db.Sagas.CountAsync();

            db.Sagas.Add(new Saga { Name = "Intruder", Slug = "intruder", Order = 9999 });
            var insert = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            AssertDenied(Assert.IsType<PostgresException>(insert.InnerException));

            foreach (var sql in new[]
            {
                """DELETE FROM "Sagas" """,
                """UPDATE "Sagas" SET "Name" = 'Intruder'""",
                """TRUNCATE "Sagas" CASCADE""",
                """CREATE TABLE "Intruder" ("Id" int)""",
            })
            {
                AssertDenied(await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql)));
            }

            Assert.Equal(sagas, await db.Sagas.CountAsync());
        }
        finally
        {
            // The pool outlives the API.
            await using (var connection = new NpgsqlConnection(reader.ConnectionString))
            {
                NpgsqlConnection.ClearPool(connection);
            }

            await DropRoleAsync(role);
        }

        static void AssertDenied(PostgresException exception) =>
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState); // 42501
    }

    [Fact]
    public async Task RateLimit_CountsAWholeIpv6NetworkAsOneCaller()
    {
        await using var factory = fixture.CreateCustomFactory(new() { ["RateLimiting:WikiBoot:PermitLimit"] = "1" });
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await GetSagasAsync(client, "2001:db8:1:1::1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetSagasAsync(client, "2001:db8:1:1:ffff::2"));
        Assert.Equal(HttpStatusCode.OK, await GetSagasAsync(client, "2001:db8:1:2::1"));
    }

    [Fact]
    public async Task RateLimit_WithClientIpHeader_GoesByIt()
    {
        await using var factory = fixture.CreateCustomFactory(new()
        {
            ["RateLimiting:WikiBoot:PermitLimit"] = "1",
            ["Proxy:ClientIpHeader"] = "X-Real-IP",
        });
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await GetSagasAsync(client, "203.0.113.1", realIp: "198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetSagasAsync(client, "203.0.113.2", realIp: "198.51.100.1"));
        Assert.Equal(HttpStatusCode.OK, await GetSagasAsync(client, "203.0.113.1", realIp: "198.51.100.2"));
    }

    private static async Task<HttpStatusCode> GetSagasAsync(HttpClient client, string forwardedFor, string? realIp = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/wiki/sagas");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        if (realIp is not null)
        {
            request.Headers.Add("X-Real-IP", realIp);
        }

        return (await client.SendAsync(request)).StatusCode;
    }

    // Same commands as the README's. Default privileges only reach the tables of whoever sets them, so it has to be the
    // user that migrates.
    private Task CreateReadOnlyRoleAsync(string role, string password, string database) =>
        ExecuteAsAdminAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD '{password}'
                NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION;
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT CONNECT ON DATABASE "{database}" TO "{role}";
            GRANT USAGE ON SCHEMA public TO "{role}";
            GRANT SELECT ON ALL TABLES IN SCHEMA public TO "{role}";
            ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO "{role}";
            """);

    // DROP OWNED also takes back what was granted, default privileges included; without it the role can't be dropped.
    private Task DropRoleAsync(string role) =>
        ExecuteAsAdminAsync(
            $"""
            DO $$
            BEGIN
                IF EXISTS (SELECT FROM pg_roles WHERE rolname = '{role}') THEN
                    DROP OWNED BY "{role}";
                    DROP ROLE "{role}";
                END IF;
            END
            $$;
            """);

    private async Task ExecuteAsAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<(string Island, string Character)> FindAnIslandAndSomeoneOnItAsync()
    {
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

        var found = await context.EventParticipants
            .OrderBy(ep => ep.Event.Id)
            .Select(ep => new { Island = ep.Event.ArcIsland.Island.Slug, Character = ep.CharacterVersion.Character.Slug })
            .FirstAsync();

        return (found.Island, found.Character);
    }

    private async Task<(int IslandId, int ArcId, int Characters)> FindTheMostCrowdedIslandAsync()
    {
        fixture.CreateClient();
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(fixture.ConnectionString).Options);

        var lastArc = await context.Arcs.OrderByDescending(a => a.GlobalOrder).FirstAsync();
        var seen = await context.EventParticipants
            .Select(ep => new { ep.Event.ArcIsland.IslandId, ep.CharacterVersion.CharacterId })
            .Distinct()
            .ToListAsync();
        var crowded = seen.GroupBy(s => s.IslandId).MaxBy(island => island.Count())!;

        return (crowded.Key, lastArc.Id, crowded.Count());
    }

    private sealed class ConnectionCounter : DbConnectionInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ConnectionOpeningAsync(connection, eventData, result, cancellationToken);
        }
    }
}
