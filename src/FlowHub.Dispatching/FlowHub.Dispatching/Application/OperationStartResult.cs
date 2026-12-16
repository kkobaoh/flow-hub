using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>運転開始要求の結果。すでにスタートしている場合も受け付けた扱いにする。</summary>
public enum OperationStartResult
{
    Accepted,
    MapPublishing,

    /// <summary>
    /// 今の版のマップが、今の検証の決まりに合わないので、スタートさせない（起動のときに読み直した版が、あとから足した決まりに合わないとき。
    /// マップの編集で直して公開し直すまで。docs/domain/traffic.md「パネルとマップ」）。
    /// </summary>
    MapNeedsRepublish,

    /// <summary>まだマップを公開していないので、スタートさせない（状態は変えない。docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。</summary>
    MapNotPublished,
}
