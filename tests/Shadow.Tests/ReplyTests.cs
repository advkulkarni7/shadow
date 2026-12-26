using System.Net;
using System.Text.Json;
using Shadow.Core;
using Shadow.Runner;

namespace Shadow.Tests;

// CheckoutAsync must turn anything a target sends back, or fails to send, into data.
// A canned handler answers, so no app or database is involved.
public sealed class ReplyTests
{
    private static readonly Checkout Request = new("REQ-1", "ORD-A", "CUS-A", "PAY-A", "Standard", 12500, "Ada Okafor");

    private static async Task<Reply> Send(Func<HttpResponseMessage> answer)
    {
        await using var sandbox = new Sandbox("unused", () => Task.CompletedTask, new Canned(answer));
        sandbox.Http.BaseAddress = new Uri("http://127.0.0.1/");
        return await sandbox.CheckoutAsync(Request);
    }

    private static HttpResponseMessage Answer(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body) };

    [Theory]
    [InlineData(200, "")]
    [InlineData(400, "")]
    [InlineData(409, "")]
    [InlineData(500, "")]
    [InlineData(200, "{\"orderId\":")]
    [InlineData(200, "<html>Server error</html>")]
    public async Task An_empty_or_invalid_body_is_kept_as_text_and_parsed_as_json_null(int status, string body)
    {
        var reply = await Send(() => Answer(status, body));
        Assert.Equal(status, reply.Status);
        Assert.Equal(body, reply.Body);
        Assert.Equal(JsonValueKind.Null, reply.Receipt.ValueKind);
        Assert.Equal("null", reply.Receipt.GetRawText());
        Assert.Null(reply.TransportError);
    }

    [Fact]
    public async Task A_response_without_content_is_an_empty_body()
    {
        var reply = await Send(() => new HttpResponseMessage(HttpStatusCode.OK));
        Assert.Equal((200, ""), (reply.Status, reply.Body));
        Assert.Equal(JsonValueKind.Null, reply.Receipt.ValueKind);
    }

    [Fact]
    public async Task A_valid_body_is_parsed_and_kept_as_text()
    {
        const string body = """{"orderId":"ORD-A"}""";
        var reply = await Send(() => Answer(200, body));
        Assert.Equal(body, reply.Body);
        Assert.Equal("ORD-A", reply.Receipt.GetProperty("orderId").GetString());
        Assert.Null(reply.TransportError);
    }

    [Fact]
    public async Task A_failed_connection_is_status_zero_with_the_error()
    {
        var reply = await Send(() => throw new HttpRequestException("Connection refused"));
        Assert.Equal((0, ""), (reply.Status, reply.Body));
        Assert.Equal(JsonValueKind.Null, reply.Receipt.ValueKind);
        Assert.StartsWith("HttpRequestException: ", reply.TransportError);
        Assert.Contains("Connection refused", reply.TransportError);
    }

    [Fact]
    public async Task A_timeout_is_status_zero_with_the_error()
    {
        // HttpClient turns a cancellation it did not ask for into its own timeout exception.
        var reply = await Send(() => throw new TaskCanceledException("Simulated timeout"));
        Assert.Equal((0, ""), (reply.Status, reply.Body));
        Assert.Equal(JsonValueKind.Null, reply.Receipt.ValueKind);
        Assert.StartsWith("TaskCanceledException: ", reply.TransportError);
    }
}
