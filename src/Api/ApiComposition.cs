using System.Text.Json.Serialization;
using Api.CircuitBreaker;
using Api.Contracts;
using Api.Currencies;
using Api.Jobs;
using Api.Orchestration;
using Api.Persistence;
using Api.ReferenceData;
using Api.Searches;
using Api.Security;
using Microsoft.EntityFrameworkCore;
using ServiceDefaults;

namespace Api;

/// <summary>What the Api is made of, and in which order it serves.</summary>
internal static class ApiComposition
{
    public static WebApplicationBuilder AddInterlineaApi(this WebApplicationBuilder builder)
    {
        builder.AddServiceDefaults();
        builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerTokenDocument>());
        builder.Services.AddApiTokens();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddOptions<JobOptions>()
            .BindConfiguration(JobOptions.Section)
            .Validate(jobs => jobs.IsValid, "Jobs: LeaseDuration > 0, ClaimWait >= 0, MaxAttempts >= 1, RetryDelay >= 0 and MinClaimInterval >= 0 are required.")
            .ValidateOnStart();
        builder.Services.AddScoped<JobQueue>();
        builder.Services.AddReferenceData(builder.Configuration);
        builder.Services.AddExchangeRates();
        builder.Services.AddOrchestration();
        builder.Services.AddCircuitBreaker();
        builder.Services.AddDbContext<InterlineaDbContext>(options =>
            options.UseNpgsql(builder.Configuration.GetConnectionString("interlinea")));
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            // The same shape as the contracts: a status reads "Queued", a trip type "RoundTrip".
            foreach (JsonConverter converter in ContractJson.Options.Converters)
                options.SerializerOptions.Converters.Add(converter);
        });
        return builder;
    }

    /// <summary>One Api instance owns the schema: it brings the base up to date before serving.</summary>
    public static async Task MigrateAsync(this WebApplication app)
    {
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InterlineaDbContext>().Database.MigrateAsync();
    }

    public static WebApplication UseInterlineaApi(this WebApplication app)
    {
        app.LoadReferenceData();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapOpenApi();
        app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Interlinea"));
        app.MapDefaultEndpoints();
        app.MapSearchEndpoints();
        app.MapWorkerEndpoints();
        return app;
    }
}
