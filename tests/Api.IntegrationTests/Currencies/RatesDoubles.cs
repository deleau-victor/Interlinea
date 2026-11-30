using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Api.IntegrationTests.Currencies;

/// <summary>The rates server, played by the test: one answer per call, in order, and every address asked.</summary>
internal sealed class RatesServer : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _answers = new();
    private string? _always;

    public List<Uri> Asked { get; } = [];

    /// <summary>Once the queued answers are spent, this document, as often as asked.</summary>
    public RatesServer AnswersAlways(string json)
    {
        _always = json;
        return this;
    }

    /// <summary>The real exchange-api file of 2026-11-30.</summary>
    public static string Sample() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Currencies", "eur.sample.json"));

    public RatesServer Answers(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _answers.Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        return this;
    }

    public RatesServer Fails() => Answers("Service Unavailable", HttpStatusCode.ServiceUnavailable);

    /// <summary>Rates published on <paramref name="date"/>: one euro buys <paramref name="usd"/> dollars and 0.83 pounds.</summary>
    public static string Rates(string date, decimal usd) =>
        $$"""{ "date": "{{date}}", "eur": { "usd": {{usd.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "gbp": 0.83 } }""";

    /// <summary>How long each answer takes to come back.</summary>
    public TimeSpan Delay { get; init; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage answer;
        lock (Asked)
        {
            Asked.Add(request.RequestUri!);
            if (_answers.Count == 0 && _always is not null)
                Answers(_always);
            answer = _answers.Count > 0 ? _answers.Dequeue()() : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, cancellationToken);
        return answer;
    }
}

/// <summary>Hands out clients that talk to <see cref="RatesServer"/> only.</summary>
internal sealed class RatesClients(RatesServer server) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(server, disposeHandler: false);
}

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = now;

    public void Advance(TimeSpan by) => Now += by;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Keeps what is logged: the logger is a port.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));
}
