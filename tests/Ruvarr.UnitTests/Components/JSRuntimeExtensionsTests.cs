using Microsoft.JSInterop;

using Ruvarr.Components;

using Shouldly;

namespace Ruvarr.UnitTests.Components;

public sealed class JSRuntimeExtensionsTests
{
    private static FakeRuntime RuntimeThrowing(Exception exception) => new FakeRuntime(() => throw exception);

    private sealed class FakeRuntime(Func<object?> respond) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            new((TValue)respond()!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            new((TValue)respond()!);
    }

    [Fact]
    public async Task TryInvokeVoidAsync_CompletesWhenCircuitIsDisconnected()
    {
        FakeRuntime js = RuntimeThrowing(new JSDisconnectedException("gone"));

        await Should.NotThrowAsync(async () => await js.TryInvokeVoidAsync("focusElement"));
    }

    [Fact]
    public async Task TryInvokeAsync_ReturnsDefaultWhenCircuitIsDisconnected()
    {
        FakeRuntime js = RuntimeThrowing(new JSDisconnectedException("gone"));

        double result = await js.TryInvokeAsync<double>("stopScrollTracking");

        result.ShouldBe(0);
    }

    [Fact]
    public async Task TryInvokeVoidAsync_PropagatesJSException()
    {
        FakeRuntime js = RuntimeThrowing(new JSException("script bug"));

        await Should.ThrowAsync<JSException>(async () => await js.TryInvokeVoidAsync("focusElement"));
    }

    [Fact]
    public async Task TryInvokeAsync_PropagatesJSException()
    {
        FakeRuntime js = RuntimeThrowing(new JSException("script bug"));

        await Should.ThrowAsync<JSException>(async () => await js.TryInvokeAsync<double>("stopScrollTracking"));
    }

    [Fact]
    public async Task TryInvokeAsync_ReturnsRuntimeResult()
    {
        FakeRuntime js = new FakeRuntime(() => 42d);

        double result = await js.TryInvokeAsync<double>("stopScrollTracking");

        result.ShouldBe(42);
    }
}
