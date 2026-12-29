using System.Net;

using Shouldly;

namespace Ruvarr.IntegrationTests.Layout;

public sealed class FaviconTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>
{
    private const string IconLink = "<link rel=\"icon\" type=\"image/svg+xml\" href=\"favicon.svg\">";

    [Fact]
    public async Task Settings_Page_Head_Links_The_Favicon_Once()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using HttpClient client = factory.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync("/settings", cancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        body.Split(IconLink).Length.ShouldBe(2);
    }

    [Fact]
    public async Task Favicon_Is_Served_As_Svg()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using HttpClient client = factory.CreateClient();

        // Act
        using HttpResponseMessage response = await client.GetAsync("/favicon.svg", cancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("image/svg+xml");
    }
}
