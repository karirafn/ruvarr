using System.Net;

using Shouldly;

namespace Ruvarr.IntegrationTests.Layout;

public sealed class ThemeAttributeTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>
{
    [Theory]
    [InlineData("ruvarr-theme=dark", "dark")]
    [InlineData("ruvarr-theme=light", "light")]
    [InlineData("ruvarr-theme=%3Cscript%3E", "system")]
    [InlineData(null, "system")]
    public async Task Html_Element_Carries_Theme_From_Cookie(string? cookie, string expectedTheme)
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using HttpClient client = factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, "/settings");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        // Act
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(cancellationToken)).ShouldContain($"<html lang=\"en\" data-theme=\"{expectedTheme}\">");
    }
}
