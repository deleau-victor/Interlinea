using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace Api.IntegrationTests;

/// <summary>
/// The Api, running in memory against a real PostgreSQL started once for the whole test
/// assembly. Locally under Podman, Testcontainers reads the Podman socket from
/// <c>~/.testcontainers.properties</c>.
/// </summary>
/// <remarks>
/// Attached to the assembly and fetched through <see cref="GetAsync"/>, not injected: test classes
/// must be public, and a public constructor cannot take this internal type.
/// </remarks>
internal sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine").Build();

    /// <summary>The factory of the current test run.</summary>
    public static async ValueTask<ApiFactory> GetAsync() =>
        await TestContext.Current.GetFixture<ApiFactory>()
        ?? throw new InvalidOperationException("ApiFactory is not attached to the test assembly.");

    public async ValueTask InitializeAsync() => await _database.StartAsync();

    public const string UserToken = "user-token-for-tests";
    public const string WorkerToken = "worker-token-for-tests";

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:interlinea", _database.GetConnectionString())
            .UseSetting("Tokens:User", UserToken)
            .UseSetting("Tokens:Worker", WorkerToken);

    /// <summary>A client presenting <paramref name="token"/>, or none.</summary>
    public HttpClient CreateClient(string? token)
    {
        HttpClient client = CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }
}
