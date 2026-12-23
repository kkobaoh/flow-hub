namespace FlowHub.Map.Contracts;

/// <summary>
/// 今のマップを読む窓口（配車、交通整理）。読むだけで、変えない。受け渡しパネルごとのキャリアの高さは <see cref="ICarrierHeights"/>。
/// </summary>
public interface IMapReader
{
    /// <summary>今の版のマップ（まだ公開していないこともある）。</summary>
    CurrentMap Current { get; }

    /// <summary>今の版の番号（公開した順に 1 から）。まだ公開していなければ 0。</summary>
    int CurrentVersion { get; }

    /// <summary>
    /// 今の版が、今の検証の決まりに合わないところ（起動のときに読み直した版が、あとから足した決まりに合わないとき）。
    /// 空でなければ、直して公開し直すまで、運転をスタートさせない（docs/domain/traffic.md「パネルとマップ」）。公開した版は、いつも空。
    /// </summary>
    IReadOnlyList<MapValidationError> CurrentProblems { get; }
}

/// <summary>今の版のマップ。</summary>
public abstract record CurrentMap
{
    /// <summary>まだ公開していない。</summary>
    public static CurrentMap NotPublished { get; } = new NoPublishedMap();
}

/// <summary>まだ公開していない。</summary>
public sealed record NoPublishedMap : CurrentMap;

/// <summary>公開中の版のマップ。</summary>
public sealed record PublishedMap(MapSnapshot Snapshot) : CurrentMap;
