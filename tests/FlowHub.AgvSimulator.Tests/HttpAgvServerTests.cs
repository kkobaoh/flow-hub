using System.Net;
using System.Text;

namespace FlowHub.AgvSimulator.Tests;

public sealed class HttpAgvServerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task コマンドを前回の番号を付けて取りに行く()
    {
        var handler = new StubHandler(_ => Json("""{ "commands": [ { "number": 3, "type": "raiseCarrier" } ] }"""));
        var server = Server(handler);

        var batch = await server.GetCommandsAsync(2, Token);

        Assert.Equal([new RaiseCarrierCommand(3)], batch.Commands);
        Assert.Equal("GET http://flowhub.test/agv/AGV%201/commands?lastReceived=2", handler.Requests.Single());
    }

    [Fact]
    public async Task 位置を聞き204ならわからないとする()
    {
        var known = Server(new StubHandler(_ => Json("""{ "panel": "A", "heading": 90 }""")));
        var unknown = Server(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent)));

        Assert.Equal(new AgvPosition("A", 90), await known.GetPositionAsync(Token));
        Assert.Null(await unknown.GetPositionAsync(Token));
    }

    [Fact]
    public async Task 通知を連番を添えたJSONで送る()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var server = Server(handler);

        var result = await server.NotifyAsync(AgvNotification.Battery(57, Charging: false), 4, Token);

        Assert.Equal(NotifyResult.Accepted, result);
        Assert.Equal("""POST http://flowhub.test/agv/AGV%201/notifications {"type":"battery","percent":57,"charging":false,"sequence":4}""", handler.Requests.Single());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task 読めないか登録されていないと断られた通知は送り直さない(HttpStatusCode status)
    {
        var server = Server(new StubHandler(_ => new HttpResponseMessage(status)));

        Assert.Equal(NotifyResult.Rejected, await server.NotifyAsync(AgvNotification.Battery(57, Charging: false), 4, Token));
    }

    [Fact]
    public async Task サーバーのエラーは送り直せる失敗にする()
    {
        var server = Server(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        await Assert.ThrowsAsync<HttpRequestException>(() => server.NotifyAsync(AgvNotification.Battery(57, Charging: false), 4, Token));
    }

    [Fact]
    public async Task 応答が時間内に来なければ時間切れにする()
    {
        var server = new HttpAgvServer(
            new HttpClient(new StubHandler(_ => throw new InvalidOperationException()) { Delay = TimeSpan.FromSeconds(30) }) { BaseAddress = new Uri("http://flowhub.test/") },
            "AGV 1",
            new HttpAgvServer.Timeouts(Poll: TimeSpan.FromMilliseconds(50), Other: TimeSpan.FromMilliseconds(50)));

        await Assert.ThrowsAsync<TimeoutException>(() => server.GetPositionAsync(Token));
    }

    private static HttpAgvServer Server(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://flowhub.test/") }, "AGV 1", HttpAgvServer.Timeouts.Default);

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public TimeSpan Delay { get; init; } = TimeSpan.Zero;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Delay, cancellationToken);
            var body = request.Content is null ? "" : " " + await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri!.AbsoluteUri}{body}");
            return respond(request);
        }
    }
}
