using FlowHub.Api.Composition;
using Microsoft.AspNetCore.Http;

namespace FlowHub.Api.Tests;

/// <summary>結果を先に返す「画面からの操作」の見分け方のテスト（docs/domain/system.md「応答時間」）。</summary>
public class ScreenOperationTests
{
    [Theory]
    [InlineData("POST", "/transports/3/cancel", true)]
    [InlineData("POST", "/devices/AA0001/stocker-setting", true)]
    [InlineData("DELETE", "/consumables/T-1", true)]
    [InlineData("GET", "/consumables/T-1/history", false)]
    [InlineData("POST", "/identity/user/logout", false)]
    [InlineData("POST", "/hubs/screen/negotiate", false)]
    public void 状態を変える頼みだけを画面からの操作とみなしログインとハブは除く(string method, string path, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;

        Assert.Equal(expected, FlowHubSystem.IsScreenOperation(context.Request));
    }
}
