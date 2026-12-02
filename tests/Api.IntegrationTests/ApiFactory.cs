using Api.Currencies;
using Api.IntegrationTests.Currencies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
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
    /// <summary>Owned by the assembly's factory only; the factories it spawns borrow it.</summary>
    private readonly PostgreSqlContainer? _container;

    private readonly Func<string> _connectionString;
    private readonly IReadOnlyDictionary<string, string> _settings;
    private readonly TimeSpan _ratesDelay;
    private readonly TimeProvider? _clock;

    /// <summary>What this Api logged, kept for the tests that check a warning was said.</summary>
    public RecordedLogs Logs { get; } = new();

    public ApiFactory()
    {
        _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        _connectionString = _container.GetConnectionString;
        _settings = new Dictionary<string, string>();
    }

    private ApiFactory(string connectionString, IReadOnlyDictionary<string, string> settings, TimeSpan ratesDelay, TimeProvider? clock)
    {
        _connectionString = () => connectionString;
        _settings = settings;
        _ratesDelay = ratesDelay;
        _clock = clock;
    }

    /// <summary>The factory of the current test run.</summary>
    public static async ValueTask<ApiFactory> GetAsync() =>
        await TestContext.Current.GetFixture<ApiFactory>()
        ?? throw new InvalidOperationException("ApiFactory is not attached to the test assembly.");

    /// <summary>
    /// Another Api on a database of its own, in the same container. The job queue is global: a
    /// test that claims "the oldest job" must not see the jobs other tests queue in parallel.
    /// The Api creates the database when it migrates.
    /// </summary>
    /// <param name="ratesDelay">How long the rates server takes to answer, so that a test can act before it does.</param>
    /// <param name="clock">The Api's clock, when the test moves time by hand.</param>
    public ApiFactory WithOwnDatabase(IReadOnlyDictionary<string, string> settings, TimeSpan ratesDelay = default, TimeProvider? clock = null)
    {
        var connection = new NpgsqlConnectionStringBuilder(_connectionString()) { Database = $"test_{Guid.NewGuid():N}" };
        return new ApiFactory(connection.ConnectionString, settings, ratesDelay, clock);
    }

    /// <summary>The same Api started again, on the same database: what it remembers is what the base holds.</summary>
    public ApiFactory Restarted() => new(_connectionString(), _settings, _ratesDelay, _clock);

    /// <remarks>
    /// The assembly's factory also builds its host here, once, before any test runs. Built on
    /// first use instead, it is built by every test class that starts in parallel, unlocked:
    /// two hosts then migrate the same base at once and one of them fails.
    /// </remarks>
    public async ValueTask InitializeAsync()
    {
        if (_container is null)
            return;

        await _container.StartAsync();
        _ = Services;
    }

    public const string UserToken = "user-token-for-tests";
    public const string WorkerToken = "worker-token-for-tests";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:interlinea", _connectionString())
            .UseSetting("Tokens:User", UserToken)
            .UseSetting("Tokens:Worker", WorkerToken)
            .UseSetting("ReferenceData:Airports", Path.Combine(AppContext.BaseDirectory, "ReferenceData", "optd_sample.csv"))
            .UseSetting("ReferenceData:Airlines", Path.Combine(AppContext.BaseDirectory, "ReferenceData", "optd_airlines_sample.csv"));
        foreach ((string key, string value) in _settings)
            builder.UseSetting(key, value);

        // The rates come from the sample: no test reaches the network.
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(ExchangeRatesSource.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new RatesServer { Delay = _ratesDelay }.AnswersAlways(RatesServer.Sample()));
            if (_clock is not null)
                services.AddSingleton(_clock);
            services.AddSingleton<ILoggerProvider>(Logs);
        });
    }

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
        if (_container is not null)
            await _container.DisposeAsync();
    }
}
