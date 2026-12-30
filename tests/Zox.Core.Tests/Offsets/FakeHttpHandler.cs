using System.Net;

namespace Zox.Core.Tests;

/// <summary>
/// Scriptable <see cref="HttpMessageHandler"/>: the test decides, per URL, what
/// each successive request returns (body, status code, or a thrown error).
/// Lets us unit-test fetch/retry/merge without touching the network.
/// </summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    /// <summary>One canned outcome for one request.</summary>
    public sealed record Reply(HttpStatusCode Status, string Body,
        Exception? Error = null, DateTimeOffset? LastModified = null,
        byte[]? RawBody = null)
    {
        public static Reply Ok(string body) => new(HttpStatusCode.OK, body);

        /// <summary>A 200 whose body is exact bytes (zip payloads, binaries).</summary>
        public static Reply Bytes(byte[] body) => new(HttpStatusCode.OK, "", RawBody: body);

        /// <summary>A 200 that also carries a Last-Modified stamp, so tests can
        /// control how FRESH a source looks (that is what the merge orders by).</summary>
        public static Reply Ok(string body, DateTimeOffset lastModified) =>
            new(HttpStatusCode.OK, body, LastModified: lastModified);

        public static Reply Fail(Exception e) => new(HttpStatusCode.InternalServerError, "", e);
        public static Reply WithStatus(HttpStatusCode s) => new(s, "");
    }

    private readonly Dictionary<string, Queue<Reply>> _replies = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Every URL we were asked for, in order (with repeats).</summary>
    public List<string> RequestedUrls { get; } = [];

    /// <summary>Header names seen on the first request (any request).</summary>
    public List<string> HeaderNames { get; } = [];

    /// <summary>Header values seen on the first request, keyed by name.</summary>
    public Dictionary<string, string> FirstHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int TotalRequests
    {
        get { lock (_gate) return RequestedUrls.Count; }
    }

    public int HitsFor(string url)
    {
        lock (_gate)
            return RequestedUrls.Count(u => u == url);
    }

    /// <summary>Queue outcomes for a URL; the last one repeats indefinitely.</summary>
    public FakeHttpHandler When(string url, params Reply[] replies)
    {
        lock (_gate)
            _replies[url] = new Queue<Reply>(replies);
        return this;
    }

    /// <summary>Shorthand for a source that serves one HPP body.</summary>
    public FakeHttpHandler WhenHpp(string url, string body) =>
        When(url, Reply.Ok(body));

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string url = request.RequestUri!.ToString();
        Reply reply;
        lock (_gate)
        {
            RequestedUrls.Add(url);
            if (FirstHeaders.Count == 0)
            {
                foreach (var h in request.Headers)
                {
                    HeaderNames.Add(h.Key);
                    FirstHeaders[h.Key] = string.Join(",", h.Value);
                }
            }
            if (_replies.TryGetValue(url, out var q) && q.Count > 0)
            {
                reply = q.Count > 1 ? q.Dequeue() : q.Peek();
            }
            else
            {
                reply = Reply.WithStatus(HttpStatusCode.NotFound);
            }
        }

        if (reply.Error is not null)
            throw reply.Error;

        var response = new HttpResponseMessage(reply.Status)
        {
            Content = reply.RawBody is not null
                ? new ByteArrayContent(reply.RawBody)
                : new StringContent(reply.Body),
        };
        if (reply.LastModified is { } lm)
            response.Content.Headers.LastModified = lm;
        return Task.FromResult(response);
    }
}