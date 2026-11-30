namespace Api.CircuitBreaker;

internal static class CircuitBreakerServices
{
    public static IServiceCollection AddCircuitBreaker(this IServiceCollection services)
    {
        services.AddOptions<BreakerOptions>()
            .BindConfiguration(BreakerOptions.Section)
            .Validate(breaker => breaker.Pause > TimeSpan.Zero, "CircuitBreaker: Pause > 0 is required.")
            .ValidateOnStart();
        services.AddScoped<Breaker>();
        services.AddScoped<Searches.SearchProgress>();
        return services;
    }
}
