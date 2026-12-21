using System.Net;
using System.Text;

namespace Streamit.Tests.Helpers;

/// <summary>
/// Answers HTTP requests from a queue, and keeps each request with its body, so tests can see what was sent.
/// </summary>
public sealed class FakeHttp : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> _answers = new();

    public sealed record Request(HttpMethod Method, Uri Uri, string? Body, IReadOnlyDictionary<string, string> Headers);

    public List<Request> Requests { get; } = [];

    public HttpClient Client() => new(this);

    /// <summary>Answers the next request with this status and JSON body.</summary>
    public FakeHttp Answer(HttpStatusCode status, string json = "") =>
        Answer(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") }));

    /// <summary>Answers the next request however the test likes, such as by throwing or never answering.</summary>
    public FakeHttp Answer(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer)
    {
        lock (_answers)
            _answers.Enqueue(answer);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(header => header.Key, header => string.Join(",", header.Value));

        Func<HttpRequestMessage, Task<HttpResponseMessage>> answer;
        lock (_answers)
        {
            Requests.Add(new Request(request.Method, request.RequestUri!, body, headers));
            answer = _answers.Count > 0 ? _answers.Dequeue() : throw new InvalidOperationException($"No answer queued for {request.RequestUri}");
        }

        return await answer(request).WaitAsync(cancellationToken);
    }
}
