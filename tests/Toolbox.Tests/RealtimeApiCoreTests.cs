using System;
using System.Threading.Tasks;
using Toolbox.Extension.RealtimeApi.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class RealtimeApiCoreTests
{
    [Fact]
    public void SseParser_ParsesMultiLineDataCommentsAndLastEventId()
    {
        var parser = new SseParser();
        Assert.Null(parser.FeedLine(": keep-alive", out string? comment));
        Assert.Equal("keep-alive", comment);

        Assert.Null(parser.FeedLine("id: evt-42", out _));
        Assert.Null(parser.FeedLine("event: metric", out _));
        Assert.Null(parser.FeedLine("data: line1", out _));
        Assert.Null(parser.FeedLine("data: line2", out _));
        SseEventRecord? evt = parser.FeedLine(string.Empty, out _);

        Assert.NotNull(evt);
        Assert.Equal("evt-42", evt!.Id);
        Assert.Equal("metric", evt.EventType);
        Assert.Equal("line1\nline2", evt.Data);
        Assert.Equal("evt-42", parser.LastEventId);
    }

    [Fact]
    public async Task LoopbackRealtimeServer_ServesWebSocketSseAndGraphQlIntrospection()
    {
        using var server = new LoopbackRealtimeServer(0);
        server.Start();

        using var ws = new WebSocketSessionService();
        var tcsFrame = new TaskCompletionSource<WebSocketFrameRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        ws.FrameLogged += frame =>
        {
            if (frame.Direction == WebSocketFrameDirection.Received && frame.Payload.Contains("ping"))
            {
                tcsFrame.TrySetResult(frame);
            }
        };

        await ws.ConnectAsync(server.WebSocketUrl);
        Assert.True(ws.IsConnected);
        await ws.SendTextAsync("ping-winui");
        WebSocketFrameRecord echo = await tcsFrame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("ping-winui", echo.Payload);
        await ws.DisconnectAsync();

        using var gql = new GraphQlClientService();
        var (schema, resp) = await gql.IntrospectAsync(server.GraphQlUrl);
        Assert.True(resp.IsSuccess, resp.ErrorMessage);
        Assert.NotNull(schema);
        Assert.NotEmpty(schema!.Types);
    }
}
