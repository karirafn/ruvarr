using System.Net;

namespace Ruvarr.IntegrationTests;

/// <summary>
/// Stands in for Sonarr's HTTP API: records every request and answers with the response
/// registered for its method and path, or 404 when none is registered.
/// </summary>
public sealed class SonarrStubHandler : HttpMessageHandler
{
    private readonly Dictionary<(HttpMethod Method, string Path), (HttpStatusCode Status, string Body)> _responses = [];
    private readonly List<RecordedRequest> _requests = [];

    public IReadOnlyList<RecordedRequest> Requests => _requests;

    public void Respond(HttpMethod method, string path, HttpStatusCode status, string body) =>
        _responses[(method, path)] = (status, body);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        string? apiKey = request.Headers.TryGetValues("X-Api-Key", out IEnumerable<string>? values) ? values.Single() : null;

        _requests.Add(new RecordedRequest(request.Method, uri, apiKey, body));

        (HttpStatusCode status, string responseBody) = _responses.TryGetValue(
            (request.Method, uri.AbsolutePath),
            out (HttpStatusCode Status, string Body) response)
            ? response
            : (HttpStatusCode.NotFound, string.Empty);

        return new HttpResponseMessage(status)
        {
            Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json"),
        };
    }
}

public sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? ApiKey, string? Body);
