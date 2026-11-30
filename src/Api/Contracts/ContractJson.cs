using System.Text.Json;
using System.Text.Json.Serialization;

namespace Api.Contracts;

/// <summary>
/// The one JSON shape of the wire and of the jsonb columns: camelCase, enums as their names
/// ("RoundTrip", "Monday"), so that a sample in <c>contracts/</c> reads the same as a column.
/// </summary>
internal static class ContractJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <exception cref="ArgumentException">The JSON is empty or does not describe a <typeparamref name="T"/>.</exception>
    public static T Deserialize<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options)
                ?? throw new ArgumentException($"Empty JSON where a {typeof(T).Name} was expected.", nameof(json));
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"Malformed {typeof(T).Name}: {e.Message}", nameof(json), e);
        }
    }

    /// <summary>A member the JSON left out arrives as null even when its type says otherwise.</summary>
    /// <exception cref="ArgumentException">The member is missing.</exception>
    public static T Required<T>(T? value, string name) where T : class =>
        value ?? throw new ArgumentException($"'{name}' is required.", name);
}
