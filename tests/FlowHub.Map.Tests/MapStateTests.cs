using FlowHub.Map.Contracts;
using FlowHub.Map.Domain;

namespace FlowHub.Map.Tests;

/// <summary>マップの今の状態（まだ公開していない・公開した版がある）ごとの、キャリアの高さの判断と移り方のテスト。</summary>
public class MapStateTests
{
    private static readonly PanelId A = new("A");
    private static readonly PanelId T = new("T");
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static MapSnapshot WithTransfer() =>
        MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(T, PanelType.Transfer, true)],
            [new Connection(A, T, 800, new Heading(0), OneWay: false)]).Snapshot!;

    private static CarrierHeightSet Measured(int height, DateTimeOffset at) => new CarrierHeightSet(new CarrierHeightSetting(height, CarrierHeightSource.Measured, at));

    private static CarrierHeightSet Manual(int height, DateTimeOffset at) => new CarrierHeightSet(new CarrierHeightSetting(height, CarrierHeightSource.Manual, at));

    [Fact]
    public void まだ公開していなければ高さは設定せず版の番号は0()
    {
        var state = MapState.Empty;

        Assert.Equal(CarrierHeightSaveResult.NoMap, state.Check(T, Measured(120, T0)));
        Assert.Equal(CurrentMap.NotPublished, state.Current);
        Assert.Equal(0, state.Version);
    }

    [Fact]
    public void 公開すると次の番号の版になり受け渡しパネルでなければ高さを設定しない()
    {
        var state = MapState.Empty.Publish(WithTransfer());

        Assert.Equal(1, state.Version);
        Assert.IsType<PublishedMap>(state.Current);
        Assert.Equal(CarrierHeightSaveResult.NotTransferPanel, state.Check(A, Manual(120, T0)));
        Assert.Equal(CarrierHeightSaveResult.Saved, state.Check(T, Measured(120, T0)));
        Assert.Equal(2, state.Publish(WithTransfer()).Version);
    }

    [Fact]
    public void AGVが測った高さは新しい設定か空にした時刻より古ければ使わず人が入れた高さはいつも使う()
    {
        var state = MapState.Empty.Publish(WithTransfer()).Apply(T, Manual(130, T0.AddMinutes(1)));

        Assert.Equal(CarrierHeightSaveResult.Superseded, state.Check(T, Measured(120, T0)));
        Assert.Equal(CarrierHeightSaveResult.Saved, state.Check(T, Measured(120, T0.AddMinutes(1)))); // 同じ時刻なら使う
        Assert.Equal(CarrierHeightSaveResult.Saved, state.Check(T, Manual(110, T0)));

        var cleared = state.Apply(T, new CarrierHeightClearedAt(T0.AddMinutes(2)));
        Assert.Equal(CarrierHeightState.None, cleared.HeightOf(T));
        Assert.Equal(CarrierHeightSaveResult.Superseded, cleared.Check(T, Measured(120, T0.AddMinutes(1))));
    }

    [Fact]
    public void 新しい版で受け渡しパネルでなくなるパネルの高さを挙げる()
    {
        var state = MapState.Empty.Publish(WithTransfer()).Apply(T, Manual(130, T0));
        var withoutTransfer = MapSnapshot.Create([new Panel(A, PanelType.Normal, false), new Panel(T, PanelType.Normal, false)], [new Connection(A, T, 800, new Heading(0), OneWay: false)]).Snapshot!;

        Assert.Equal([T], state.HeightsLostBy(withoutTransfer));
        Assert.Empty(state.HeightsLostBy(WithTransfer()));
    }
}
