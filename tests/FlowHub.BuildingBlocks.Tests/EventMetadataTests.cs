using FlowHub.BuildingBlocks.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.BuildingBlocks.Tests;

/// <summary>イベントのメタデータの作り方のテスト。</summary>
public class EventMetadataTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void イベントIDは起きた時刻の順に並ぶGUIDv7にする()
    {
        var time = new FakeTimeProvider(Now);
        var first = EventMetadata.CreateRoot("transport:1", time);
        time.Advance(TimeSpan.FromMilliseconds(5));
        var second = EventMetadata.CreateFrom(first, time);

        Assert.Equal(7, first.EventId.Version);
        Assert.Equal(7, second.EventId.Version);
        Assert.True(first.EventId.CompareTo(second.EventId) < 0); // 時刻の順に並ぶ
        Assert.Equal(Now.ToUnixTimeMilliseconds(), UnixMillisecondsOf(first.EventId)); // 時刻は渡した TimeProvider から取る
        Assert.Equal((first.CorrelationId, (Guid?)first.EventId), (second.CorrelationId, second.CausationId));
    }

    [Fact]
    public void 同じ時刻に作ってもイベントIDは重ならない()
    {
        var time = new FakeTimeProvider(Now);

        var ids = Enumerable.Range(0, 100).Select(_ => EventMetadata.CreateRoot("x", time).EventId).ToHashSet();

        Assert.Equal(100, ids.Count);
    }

    /// <summary>GUID v7 の先頭 48 ビット（Unix 時刻のミリ秒）。</summary>
    private static long UnixMillisecondsOf(Guid id)
    {
        var bytes = id.ToByteArray(bigEndian: true);
        return ((long)bytes[0] << 40) | ((long)bytes[1] << 32) | ((long)bytes[2] << 24) | ((long)bytes[3] << 16) | ((long)bytes[4] << 8) | bytes[5];
    }
}
