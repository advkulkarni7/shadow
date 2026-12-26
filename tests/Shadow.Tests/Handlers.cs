namespace Shadow.Tests;

// Test-only HTTP handlers. They sit on Shadow's side of the HTTP boundary, between the
// sandbox's HttpClient and the real app, so the Northstar apps never change.

// Answers every request itself. Nothing reaches an app.
internal sealed class Canned(Func<HttpResponseMessage> answer) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(answer());
}
