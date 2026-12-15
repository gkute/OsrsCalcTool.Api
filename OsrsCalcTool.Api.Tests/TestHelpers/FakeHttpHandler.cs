using System.Net;

namespace OsrsCalcTool.Api.Tests.TestHelpers;

/// <summary>
/// Fake upstream handler. Each call consumes the next queued step; the last step repeats.
/// A step is either a response (status code + body) or an exception to throw.
/// </summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly List<Func<HttpResponseMessage>> _steps = [];
    private int _callCount;

    public int CallCount => _callCount;

    public FakeHttpHandler(string responseJson, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        AddResponse(responseJson, statusCode);
    }

    private FakeHttpHandler() { }

    public static FakeHttpHandler Throwing(Func<Exception> exceptionFactory)
    {
        var handler = new FakeHttpHandler();
        handler._steps.Add(() => throw exceptionFactory());
        return handler;
    }

    public static FakeHttpHandler Sequence(params (HttpStatusCode StatusCode, string Body)[] responses)
    {
        if (responses is null || responses.Length == 0)
            throw new ArgumentException("At least one response is required.", nameof(responses));

        var handler = new FakeHttpHandler();
        foreach (var (statusCode, body) in responses)
            handler.AddResponse(body, statusCode);
        return handler;
    }

    /// <summary>Queues another response after the steps added so far.</summary>
    public FakeHttpHandler ThenRespond(string body, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        AddResponse(body, statusCode);
        return this;
    }

    private void AddResponse(string body, HttpStatusCode statusCode) =>
        _steps.Add(() => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        });

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var index = Math.Min(Interlocked.Increment(ref _callCount) - 1, _steps.Count - 1);
        return Task.FromResult(_steps[index]());
    }
}
