namespace Api.Orchestration;

internal static class OrchestrationServices
{
    public static IServiceCollection AddOrchestration(this IServiceCollection services)
    {
        services.AddOptions<SearchRulesOptions>()
            .BindConfiguration(SearchRulesOptions.Section)
            .Validate(rules => rules.IsValid(), "SearchRules: a currency, VerifyTopN >= 1, and weights and connection rules the domain accepts.")
            .ValidateOnStart();
        services.AddScoped<SearchOrchestrator>();
        return services;
    }
}
