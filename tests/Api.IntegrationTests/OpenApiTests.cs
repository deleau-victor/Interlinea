using System.Text.Json;

namespace Api.IntegrationTests;

public sealed class OpenApiTests
{
    [Fact]
    public async Task TheDocument_DeclaresTheBearerToken_ForTheSwaggerToSendIt()
    {
        // Arrange — the "Authorize" button only appears for a declared security scheme.
        using HttpClient client = (await ApiFactory.GetAsync()).CreateClient(token: null);

        // Act
        string body = await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        using var document = JsonDocument.Parse(body);
        JsonElement scheme = document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        (scheme.GetProperty("type").GetString(), scheme.GetProperty("scheme").GetString()).Should().Be(("http", "bearer"));
        document.RootElement.GetProperty("security").EnumerateArray()
            .Select(requirement => requirement.EnumerateObject().Select(property => property.Name).ToList())
            .Should().ContainSingle().Which.Should().Equal("Bearer");
    }
}
