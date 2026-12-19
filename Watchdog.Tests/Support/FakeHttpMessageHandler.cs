using System.Net;

namespace Watchdog.Tests.Support;

/// <summary>
/// A stubbed <see cref="HttpMessageHandler"/> for contract tests: it records the
/// request it received and returns a scripted response. No network is used. A
/// route function maps (method, path) to a canned status + JSON body so one
/// handler can serve a whole flow.
/// </summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, (HttpStatusCode Status, string Body, string? RetryAfter)> _route;

    public List<HttpRequestMessage> Requests { get; } = new();
    public List<string?> RequestBodies { get; } = new();

    public FakeHttpMessageHandler(
        Func<HttpRequestMessage, (HttpStatusCode Status, string Body, string? RetryAfter)> route)
        => _route = route;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Buffer the body now (it is not replayable later).
        string? body = null;
        if (request.Content is not null)
        {
            body = await request.Content.ReadAsStringAsync(cancellationToken);
        }
        Requests.Add(request);
        RequestBodies.Add(body);

        var (status, respBody, retryAfter) = _route(request);
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(respBody, System.Text.Encoding.UTF8, "application/json"),
        };
        if (retryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        }
        return response;
    }
}
