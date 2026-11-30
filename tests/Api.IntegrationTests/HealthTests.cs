using System.Net;

namespace Api.IntegrationTests;

public sealed class HealthTests
{

    [Fact]
    public async Task Health_AnswersHealthy()
    {
        // Arrange
        using HttpClient client = (await ApiFactory.GetAsync()).CreateClient();

        // Act
        HttpResponseMessage response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be("Healthy");
    }

    [Fact]
    public async Task Alive_AnswersHealthy()
    {
        // Arrange
        using HttpClient client = (await ApiFactory.GetAsync()).CreateClient();

        // Act
        HttpResponseMessage response = await client.GetAsync(new Uri("/alive", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OpenApiDocument_IsServed()
    {
        // Arrange — the Swagger UI reads it: no document, no Swagger.
        using HttpClient client = (await ApiFactory.GetAsync()).CreateClient();

        // Act
        HttpResponseMessage response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
