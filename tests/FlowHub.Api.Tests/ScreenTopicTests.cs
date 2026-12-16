using FlowHub.Api.Composition.Screens;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>画面へ送る様子の1つの種類（読んで、変わったら番号を進める）と、種類の一覧のテスト。</summary>
public class ScreenTopicTests
{
    private string _state = "a";

    private ScreenTopic<string> Topic() => new("letters", () => _state, (version, state) => $"{version}:{state}", StringComparer.Ordinal);

    [Fact]
    public void 初めて読んだ様子を番号1にする()
    {
        var topic = Topic();

        var applied = topic.Read().TryApply(out var message);

        Assert.True(applied);
        Assert.Equal(new ScreenMessage("letters", "1:a"), message);
        Assert.Equal(message, topic.Current);
    }

    [Fact]
    public void 同じ中身なら番号を進めず変わったら番号を進める()
    {
        var topic = Topic();
        topic.Read().TryApply(out _);

        var same = topic.Read().TryApply(out var unchanged);
        _state = "b";
        var changed = topic.Read().TryApply(out var advanced);

        Assert.False(same);
        Assert.Equal(new ScreenMessage("letters", "1:a"), unchanged);
        Assert.True(changed);
        Assert.Equal(new ScreenMessage("letters", "2:b"), advanced);
        Assert.Equal(advanced, topic.Current);
    }

    [Fact]
    public void 読んだ時点の中身を当てる()
    {
        var topic = Topic();
        var reading = topic.Read();

        _state = "b"; // 読んだあとに変わっても、当てるのは読んだときの中身
        reading.TryApply(out var message);

        Assert.Equal(new ScreenMessage("letters", "1:a"), message);
    }

    [Fact]
    public void まだ読んでいなければ今の様子はない()
    {
        Assert.Throws<InvalidOperationException>(() => Topic().Current);
    }

    [Fact]
    public void 様子の種類の一覧は送る名前が重ならず決まった順に並ぶ()
    {
        var sources = new ScreenSources(() => false, () => [], () => [], () => ScreenMapState.Empty, () => new([], [], []), () => [], () => [], () => FleetScreenState.Empty, () => new ScreenConfiguration(new ConsumablesConfigurationView([], [], [], []), [], []), () => WorksScreenState.Empty);

        var methods = ScreenTopics.From(sources).Select(t => t.Method).ToArray();

        Assert.Equal(
            [
                ScreenFeed.SystemStatusMethod,
                ScreenFeed.AgvsMethod,
                ScreenFeed.MessagesMethod,
                ScreenFeed.MapMethod,
                ScreenFeed.EquipmentMethod,
                ScreenFeed.TransportsMethod,
                ScreenFeed.ConsumablesMethod,
                ScreenFeed.FleetMethod,
                ScreenFeed.ConfigurationMethod,
                ScreenFeed.WorksMethod,
                ScreenFeed.HostLinkMethod,
                ScreenFeed.WorkWatchMethod,
                ScreenFeed.ContainersMethod,
            ],
            methods);
        Assert.Equal(methods.Length, methods.Distinct(StringComparer.Ordinal).Count());
    }
}
