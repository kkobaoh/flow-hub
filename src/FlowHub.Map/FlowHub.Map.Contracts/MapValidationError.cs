namespace FlowHub.Map.Contracts;

/// <summary>
/// マップの検証の違反の種類。
/// </summary>
public enum MapValidationErrorCode
{
    /// <summary>パネルの ID が重複している。</summary>
    DuplicatePanelId,

    /// <summary>特殊消耗品受け渡しパネルに、キャリアを下ろす角度が設定されていない。</summary>
    MissingCarrierLoweringHeading,

    /// <summary>特殊消耗品受け渡しパネルに、充電ピンが設置されている。</summary>
    ChargingPinOnSpecialTransferPanel,

    /// <summary>特殊消耗品受け渡しパネルでないパネルに、キャリアを下ろす角度が設定されている。</summary>
    CarrierLoweringHeadingOnOtherPanel,

    /// <summary>通常パネルに充電ピンが設置されている。</summary>
    ChargingPinOnNormalPanel,

    /// <summary>つながりが、存在しないパネルを指している。</summary>
    UnknownPanel,

    /// <summary>パネルが自分自身につながっている。</summary>
    SelfConnection,

    /// <summary>同じパネルの組が二重につながっている。</summary>
    DuplicateConnection,

    /// <summary>つながりの距離が正の値でない。</summary>
    NonPositiveDistance,

    /// <summary>受け渡しパネルか待機パネルが一方通行のつながりを持っている。</summary>
    OneWayToDeadEnd,

    /// <summary>受け渡しパネルか待機パネルのつながりが1つでない。</summary>
    DeadEndMustHaveSingleConnection,

    /// <summary>受け渡しパネルか待機パネルの隣が通常パネルでない。</summary>
    DeadEndMustConnectToNormalPanel,

    /// <summary>マップが離れ島に分かれている（<see cref="MapValidationOptions.RequireConnected"/> を指定したときだけ）。</summary>
    NotConnected,

    /// <summary>島の中に、一方通行のせいで入れるのに出られない区画がある（常に検証する）。</summary>
    NotStronglyConnected,

    /// <summary>描く情報に、パネルの位置がない。</summary>
    MissingPlacement,

    /// <summary>描く情報に、マップにないパネルの位置がある。</summary>
    PlacementForUnknownPanel,

    /// <summary>同じ格子に2枚以上のパネルがある。</summary>
    DuplicateGridPosition,

    /// <summary>受け渡しパネルでも特殊消耗品受け渡しパネルでもないパネルに、外形がある。</summary>
    OutlineOnNonTransferPanel,

    /// <summary>上下左右に隣り合うパネルの十字の交点の間（位置から計算した距離）が、最小の距離より短い。</summary>
    CrossDistanceTooShort,

    /// <summary>上下左右に隣り合う、つながっているパネルのつながりの距離が、最小の距離より短い。</summary>
    ConnectionDistanceTooShort,

    /// <summary>下書きの値が、値の型にできない（ID が空、知らない種類、範囲の外の角度など）。</summary>
    InvalidValue,
}

/// <summary>
/// マップの検証の違反。
/// </summary>
/// <param name="Code">違反の種類。</param>
/// <param name="Message">画面などに表示するためのメッセージ（日本語）。</param>
/// <param name="EnglishMessage">同じことを、画面を英語で使う人に見せる文。</param>
public sealed record MapValidationError(MapValidationErrorCode Code, string Message, string EnglishMessage);
