using System.Net;

namespace Zox.Core.Tests;

/// <summary>
/// Scriptable HTTP handler for the community client tests: records every
/// request (method, URL, headers, body) and answers through a delegate.
/// </summary>
internal sealed class BoardHandler : HttpMessageHandler
{
    public sealed record Request(
        string Method,
        string Url,
        string Body,
        string? Authorization,
        string? AdminKey,
        string? UserAgent);

    public sealed record Reply(HttpStatusCode Status, string Body, Exception? Error = null)
    {
        public static Reply Ok(string body) => new(HttpStatusCode.OK, body);
        public static Reply WithStatus(HttpStatusCode status, string body = "") => new(status, body);
    }

    public List<Request> Requests { get; } = [];

    public Func<Request, Reply> Respond { get; set; } =
        _ => new Reply(HttpStatusCode.NotFound, "");

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? ""
            : await request.Content.ReadAsStringAsync(cancellationToken);

        request.Headers.TryGetValues("X-Admin-Key", out var adminValues);
        request.Headers.TryGetValues("User-Agent", out var agentValues);

        var recorded = new Request(
            request.Method.Method,
            request.RequestUri!.AbsoluteUri,
            body,
            request.Headers.Authorization?.ToString(),
            adminValues?.FirstOrDefault(),
            agentValues?.FirstOrDefault());

        Requests.Add(recorded);

        Reply reply = Respond(recorded);
        if (reply.Error is not null)
            throw reply.Error;

        return new HttpResponseMessage(reply.Status)
        {
            Content = new StringContent(reply.Body),
        };
    }
}
