using System.Net;
using System.Text.Json;

namespace Shadow.Tests;

// Test-only HTTP handlers. They sit on Shadow's side of the HTTP boundary, between the
// sandbox's HttpClient and the real app, so the Northstar apps never change.

// Answers every request itself. Nothing reaches an app.
internal sealed class Canned(Func<HttpResponseMessage> answer) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(answer());
}

internal enum Fault { EmptyOk, ConflictWithoutForwarding, DropWithoutForwarding, ServerError, Timeout }

// Passes every request through, except the one with `requestId`, which gets `fault`.
// ConflictWithoutForwarding answers 409 itself and DropWithoutForwarding fails the connection,
// so that request never reaches the app and nothing is written. The other faults let the app
// run and commit, then replace or drop its reply.
internal sealed class Inject(string requestId, Fault fault) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using (var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)))
        {
            if (sent.RootElement.GetProperty("requestId").GetString() != requestId)
                return await base.SendAsync(request, token);
        }
        if (fault == Fault.ConflictWithoutForwarding) return new HttpResponseMessage(HttpStatusCode.Conflict);
        if (fault == Fault.DropWithoutForwarding)
            throw new HttpRequestException("Simulated connection failure before the app saw the request.");

        using var real = await base.SendAsync(request, token);
        return fault switch
        {
            Fault.EmptyOk => new HttpResponseMessage(HttpStatusCode.OK),
            Fault.ServerError => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            // HttpClient reports this exactly like its own timeout.
            _ => throw new TaskCanceledException("Simulated timeout after the app committed.")
        };
    }
}
