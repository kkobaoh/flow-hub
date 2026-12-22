using FlowHub.Traffic.Contracts;

namespace FlowHub.Tests.Shared;

/// <summary>交通整理のテストを短く書くための呼び方（本番は、どれも元の口を使う）。</summary>
internal static class TrafficShortcuts
{
    /// <summary>AGV の種類を登録する（名前は ID と同じ。特殊消耗品受け渡しパネルは走れない）。断られたら、テストの準備の誤り。</summary>
    public static Task AddAgvTypeAsync(this ITrafficRegistry registry, string id, AgvMotion motion, CancellationToken cancellationToken) =>
        registry.AddAgvTypeAsync(id, motion, canTravelSpecialTransfer: false, cancellationToken);

    /// <summary>AGV の種類を登録する（名前は ID と同じ）。断られたら、テストの準備の誤り。</summary>
    public static async Task AddAgvTypeAsync(this ITrafficRegistry registry, string id, AgvMotion motion, bool canTravelSpecialTransfer, CancellationToken cancellationToken)
    {
        var result = await registry.AddAgvTypeAsync(new AgvTypeSettings(id, id, motion, canTravelSpecialTransfer), cancellationToken);
        if (result != AgvTypeSaveResult.Saved)
        {
            throw new InvalidOperationException($"AGV の種類 {id} を登録できません（{result}）。");
        }
    }

    /// <summary>コントロールステータスを切り替える（今のステータスによる確かめはしない）。</summary>
    public static Task<bool> ChangeControlStatusAsync(this ITrafficService traffic, AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken) =>
        traffic.ChangeControlStatusAsync(id, target, position, _ => { }, cancellationToken);
}
