using FlowHub.Api.Composition;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 搬送の HTTP の窓口が、画面へ返す結果の言葉のテスト。
/// 進んでいる搬送の取りやめの結果は、上位の窓口（docs/host-protocol.md「2. 搬送を取りやめる」）と同じ言葉にそろえる（2026-12-16 に決定）。
/// </summary>
public sealed class TransportEndpointsTests
{
    [Theory]
    [InlineData(TransportCancelResult.Canceled, "canceled")]
    [InlineData(TransportCancelResult.Canceling, "stoppingAfterTransfer")] // 受け渡しを終えてから止める
    [InlineData(TransportCancelResult.Completing, "completingTransport")] // 最後まで終えて完了にする
    [InlineData(TransportCancelResult.NotCancelable, "notCancelable")]
    public void 取りやめの結果を上位の窓口と同じ言葉で返す(TransportCancelResult result, string expected)
    {
        Assert.Equal(expected, TransportEndpoints.CancelResultText(result));
    }

    [Fact]
    public void 知らない搬送の取りやめの結果は言葉にしない()
    {
        // 知らない搬送は 404 で返すので、言葉はない
        Assert.Throws<ArgumentOutOfRangeException>(() => TransportEndpoints.CancelResultText(TransportCancelResult.UnknownTransport));
    }
}
