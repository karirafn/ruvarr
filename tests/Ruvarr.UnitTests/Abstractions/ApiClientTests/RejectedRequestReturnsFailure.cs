using Microsoft.Extensions.Logging.Abstractions;

using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

using Ruvarr.Abstractions;

using Shouldly;

namespace Ruvarr.UnitTests.Abstractions.ApiClientTests;

public sealed class RejectedRequestReturnsFailure
{
    private sealed record Body(string Value);

    public static TheoryData<ExecutionRejectedException> Rejections => new()
    {
        new TimeoutRejectedException("The operation didn't complete within the allowed timeout."),
        new BrokenCircuitException("The circuit is now open and is not allowing calls."),
    };

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task GetAsync_WhenPipelineRejects_ReturnsRequestFailed(ExecutionRejectedException rejection)
    {
        using HttpClient httpClient = CreateHttpClient(rejection);
        TestableApiClient sut = new(NullLogger.Instance, httpClient);

        Result<Body> result = await sut.TestGetAsync<Body>("/test", TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(ApiClientErrors.RequestFailedCode);
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task GetMany_WhenPipelineRejects_ReturnsRequestFailed(ExecutionRejectedException rejection)
    {
        using HttpClient httpClient = CreateHttpClient(rejection);
        TestableApiClient sut = new(NullLogger.Instance, httpClient);

        Result<IReadOnlyList<Body>> result = await sut.TestGetMany<Body>("/test", TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(ApiClientErrors.RequestFailedCode);
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task SendAsync_WhenPipelineRejects_ReturnsRequestFailed(ExecutionRejectedException rejection)
    {
        using HttpClient httpClient = CreateHttpClient(rejection);
        TestableApiClient sut = new(NullLogger.Instance, httpClient);

        RuvarrResult result = await sut.TestSend("/test", TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(ApiClientErrors.RequestFailedCode);
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task PostAsync_WhenPipelineRejects_LogsAndReturns(ExecutionRejectedException rejection)
    {
        using HttpClient httpClient = CreateHttpClient(rejection);
        TestableApiClient sut = new(NullLogger.Instance, httpClient);

        await Should.NotThrowAsync(() => sut.TestPost("/test", TestContext.Current.CancellationToken));
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task PostAsyncWithResponse_WhenPipelineRejects_ReturnsNull(ExecutionRejectedException rejection)
    {
        using HttpClient httpClient = CreateHttpClient(rejection);
        TestableApiClient sut = new(NullLogger.Instance, httpClient);

        Body? result = await sut.TestPostWithResponse("/test", TestContext.Current.CancellationToken);

        result.ShouldBeNull();
    }

    [Fact]
    public async Task GetAsync_WhenCallerCancels_PropagatesOperationCanceledException()
    {
        using HttpClient httpClient = CreateHttpClient(new OperationCanceledException());
        TestableApiClient sut = new(NullLogger.Instance, httpClient);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => sut.TestGetAsync<Body>("/test", cts.Token));
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "Handler is disposed by HttpClient via disposeHandler: true")]
    private static HttpClient CreateHttpClient(Exception exception) =>
        new(new ThrowingHandler(exception), disposeHandler: true) { BaseAddress = new Uri("http://localhost") };

    private sealed class TestableApiClient(ILogger logger, HttpClient httpClient) : ApiClient(logger, httpClient)
    {
        public Task<Result<TResponse>> TestGetAsync<TResponse>(string path, CancellationToken cancellationToken)
            where TResponse : notnull =>
            GetAsync<TResponse>(path, cancellationToken);

        public Task<Result<IReadOnlyList<TResponse>>> TestGetMany<TResponse>(string path, CancellationToken cancellationToken)
            where TResponse : notnull =>
            GetMany<TResponse>(path, cancellationToken);

        public Task TestPost(string path, CancellationToken cancellationToken) =>
            PostAsync(path, new Body("x"), cancellationToken);

        public Task<Body?> TestPostWithResponse(string path, CancellationToken cancellationToken) =>
            PostAsync<Body, Body>(path, new Body("x"), cancellationToken);

        public Task<RuvarrResult> TestSend(string path, CancellationToken cancellationToken) =>
            SendAsync(HttpMethod.Put, path, new Body("x"), cancellationToken);
    }

    private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exception);
    }
}
