using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 不足と回収の判断にかかわる在庫が変わった（設定の変更、入庫、廃棄リクエスト、受け渡しの完了）。搬送計画が判断をやり直す。
/// </summary>
public sealed record StockChanged(EventMetadata Metadata) : IIntegrationEvent;

/// <summary>
/// 受け渡しの完了の通知の ID が、頼んだものと食い違った。所在は通知を正として更新した（ログに残し、画面で警告する）。
/// </summary>
/// <param name="Missing">頼んだのに、通知に入っていなかった消耗品。</param>
/// <param name="Unexpected">頼んでいないのに、通知に入っていた消耗品。</param>
/// <param name="UnknownIds">登録されていない消耗品の ID。</param>
public sealed record TransferMismatched(
    EventMetadata Metadata,
    TransportId Transport,
    IReadOnlyList<ConsumableId> Missing,
    IReadOnlyList<ConsumableId> Unexpected,
    IReadOnlyList<ConsumableId> UnknownIds) : IIntegrationEvent;

/// <summary>
/// 装置からの通知が、記録と食い違った。所在は通知を正として更新した（ログに残し、画面で警告する）。
/// </summary>
/// <param name="Mismatched">記録と食い違った消耗品。</param>
public sealed record DeviceReportMismatched(EventMetadata Metadata, DeviceSerialNumber Device, DeviceReportKind Report, IReadOnlyList<ConsumableId> Mismatched) : IIntegrationEvent;

/// <summary>記録と食い違うことのある、装置からの通知の種類。</summary>
public enum DeviceReportKind
{
    /// <summary>加工部に取り込んだ。</summary>
    TakenIntoProcessing,

    /// <summary>ストッカーに戻した。</summary>
    ReturnedToStocker,

    /// <summary>受け渡し部からストッカーに入れた。</summary>
    StoredInStocker,

    /// <summary>プレートの置き場所に戻した。</summary>
    ReturnedToPlate,
}

/// <summary>
/// ステーションからの知らせが、記録と食い違った。所在は知らせを正として更新した（ログに残し、画面で警告する）。
/// </summary>
/// <param name="Mismatched">記録と食い違った消耗品（未登録の ID を含む）。</param>
public sealed record StationReportMismatched(EventMetadata Metadata, StationSerialNumber Station, StationReportKind Report, IReadOnlyList<ConsumableId> Mismatched) : IIntegrationEvent;

/// <summary>記録と食い違うことのある、ステーションからの知らせの種類。</summary>
public enum StationReportKind
{
    /// <summary>消耗品の ID を読み取った。</summary>
    Read,

    /// <summary>消耗品が出た。</summary>
    Shipped,

    /// <summary>消耗品を廃棄品として排出した。</summary>
    Discarded,
}

/// <summary>
/// 装置での受け渡しの許可を、出さずに断った。搬送は受け渡し待ちのまま止まる（ログに残し、画面で知らせる。ユーザーに確かめてもらう）。
/// </summary>
/// <param name="Reason">断った理由。</param>
/// <param name="Consumables">理由にかかわる消耗品（スロットが足りないときは降ろす消耗品、ストッカーにないときはストッカーにない消耗品）。</param>
public sealed record TransferPermissionRefused(
    EventMetadata Metadata,
    TransportId Transport,
    DeviceSerialNumber Device,
    TransferRefusalReason Reason,
    IReadOnlyList<ConsumableId> Consumables) : IIntegrationEvent;

/// <summary>受け渡しの許可を断った理由。</summary>
public enum TransferRefusalReason
{
    /// <summary>降ろす消耗品の数より、空いているスロットが足りない。</summary>
    NotEnoughFreeSlots,

    /// <summary>回収する消耗品が、記録上ストッカーにない（登録されていないものを含む）。</summary>
    NotInStocker,
}

/// <summary>
/// 受け渡しの許可を断ったまま、受け渡し待ちで止まっている搬送（画面の搬送の一覧に、断ったわけと「許可を頼み直す」を出す）。
/// </summary>
/// <param name="Reason">最後に断ったわけ。</param>
/// <param name="Consumables">わけにかかわる消耗品。</param>
public sealed record RefusedTransfer(TransportId Transport, DeviceSerialNumber Device, TransferRefusalReason Reason, IReadOnlyList<ConsumableId> Consumables);

/// <summary>許可を頼み直した結果（docs/domain/consumables.md「許可を断ったあとの頼み直し」）。</summary>
public abstract record PermissionRetryResult
{
    private protected PermissionRetryResult()
    {
    }

    /// <summary>許可した（装置へ許可を出した。届かなかったときは、ほかの通信と同じく画面で知らせる）。</summary>
    public static PermissionRetryResult Granted { get; } = new PermissionGranted();

    /// <summary>許可を断っていない搬送（断っていない、取りやめた、終わった）なので、頼み直せない。</summary>
    public static PermissionRetryResult NotRefused { get; } = new PermissionNotRefused();

    /// <summary>いまは許可を出せない（運転状態が停止、搬送が一時停止・中断）ので、頼み直さなかった。</summary>
    public static PermissionRetryResult NotNow(TransferReadiness readiness) => new PermissionNotNow(readiness);

    /// <summary>また断った（画面の通知は重ねて出さない）。</summary>
    public static PermissionRetryResult RefusedAgain(TransferRefusalReason reason, IReadOnlyList<ConsumableId> consumables) => new PermissionRefusedAgain(reason, consumables);
}

/// <summary>許可した。</summary>
public sealed record PermissionGranted : PermissionRetryResult
{
    internal PermissionGranted()
    {
    }
}

/// <summary>頼み直せない。</summary>
public sealed record PermissionNotRefused : PermissionRetryResult
{
    internal PermissionNotRefused()
    {
    }
}

/// <summary>いまは許可を出せないので、頼み直さなかった。</summary>
public sealed record PermissionNotNow : PermissionRetryResult
{
    internal PermissionNotNow(TransferReadiness readiness)
    {
        if (readiness is not (TransferReadiness.SystemStopped or TransferReadiness.Paused or TransferReadiness.Interrupted))
        {
            throw new ArgumentOutOfRangeException(nameof(readiness), readiness, "いまは出せないわけではありません。");
        }

        Readiness = readiness;
    }

    public TransferReadiness Readiness { get; }
}

/// <summary>また断った。</summary>
public sealed record PermissionRefusedAgain : PermissionRetryResult
{
    internal PermissionRefusedAgain(TransferRefusalReason reason, IReadOnlyList<ConsumableId> consumables)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        Reason = reason;
        Consumables = consumables;
    }

    public TransferRefusalReason Reason { get; }

    public IReadOnlyList<ConsumableId> Consumables { get; }
}

/// <summary>ステーションに頼んだプレートに、決まった時間（既定は5分）たっても、応答もできた知らせもない（画面で知らせ、ユーザーに任せる）。</summary>
public sealed record PlateRequestUnanswered(EventMetadata Metadata, PlateRequestId Request, StationSerialNumber Station, DeviceSerialNumber Device, int Place) : IIntegrationEvent;

/// <summary>
/// 補充を頼んでから決めた時間（既定は60分）たっても、その品種の補充が入庫されない（頼みが失われたおそれがある。画面で知らせる）。
/// 知らせるのは、待ちはじめ（まだ入庫されていない数が 0 から増えたとき）から決めた時間がたったときに1回。
/// </summary>
/// <param name="Outstanding">知らせるときの、まだ入庫されていない数。</param>
/// <param name="WaitingSince">待ちはじめた時刻。</param>
public sealed record ReplenishmentOverdue(EventMetadata Metadata, VarietyId Variety, int Outstanding, DateTimeOffset WaitingSince) : IIntegrationEvent;

/// <summary>
/// ステーションに出庫を頼んでから決めた時間（既定は60分）たっても、出た知らせが来ない（頼みが失われたおそれがある。画面で知らせる）。
/// 知らせるのは、頼んだ時刻から決めた時間がたったときに1回。
/// </summary>
/// <param name="RequestedAt">頼んだ時刻。</param>
public sealed record ShipmentOverdue(EventMetadata Metadata, ConsumableId Consumable, StationSerialNumber Station, DateTimeOffset RequestedAt) : IIntegrationEvent;

/// <summary>
/// 装置から、記録ではプレートのない置き場所についての知らせが来た（記録と食い違っている。画面で知らせる）。
/// 装置の知らせを正とし、置き場所の設定からプレートの種類がわかれば、プレートがあるものとして記録を直す。
/// </summary>
/// <param name="Recorded">プレートがあるものとして記録を直したか。置き場所の設定がなく、プレートの種類がわからなければ false（人が確かめる）。</param>
/// <param name="Report">どの知らせか。</param>
public sealed record UnrecordedPlateReported(EventMetadata Metadata, DeviceSerialNumber Device, int Place, bool Recorded, UnrecordedPlateReport Report) : IIntegrationEvent;

/// <summary>記録ではプレートのない置き場所についての、装置からの知らせの種類。</summary>
public enum UnrecordedPlateReport
{
    /// <summary>プレートごとの回収の指示（直したら、回収する）。</summary>
    RecoveryInstruction,

    /// <summary>加工部から、その置き場所に戻した（直したら、戻した消耗品をそのプレートに載せる。直せなければ、消耗品を所在不明にする）。</summary>
    ReturnedToPlate,
}

/// <summary>外部へ出した通信の中身。</summary>
public enum ExternalCall
{
    /// <summary>受け渡しの許可（装置、ステーション）。</summary>
    TransferPermission,

    /// <summary>出庫の頼み（ステーション）。</summary>
    Shipment,

    /// <summary>補充の頼み（上位システム）。</summary>
    Replenishment,

    /// <summary>段取り替えのエラーの知らせ（上位システム）。</summary>
    SetupError,

    /// <summary>プレートの頼み（ステーション）。</summary>
    PlateRequest,
}

/// <summary>通信の相手。</summary>
public abstract record ExternalPartner
{
    private protected ExternalPartner()
    {
    }

    /// <summary>上位システム。</summary>
    public static ExternalPartner Upstream { get; } = new UpstreamPartner();
}

/// <summary>装置。</summary>
public sealed record DevicePartner(DeviceSerialNumber Device) : ExternalPartner;

/// <summary>ステーション。</summary>
public sealed record StationPartner(StationSerialNumber Station) : ExternalPartner;

/// <summary>上位システム。</summary>
public sealed record UpstreamPartner : ExternalPartner
{
    internal UpstreamPartner()
    {
    }
}

/// <summary>
/// 外部（装置、ステーション、上位システム）との通信に失敗した（つながらない、時間切れ）。届いたかわからないので、頼んだものとして扱い、
/// 同じ依頼は出し直さない（画面で知らせる。ユーザーが相手を確かめる）。
/// </summary>
public sealed record ExternalCallFailed(EventMetadata Metadata, ExternalPartner Partner, ExternalCall Call) : IIntegrationEvent;

/// <summary>
/// 受け渡しの完了を、所在とプレートの記録には残したが、配車へ「受け渡しが済んだ」と伝えられなかった。受け渡しの窓口が同じ完了を届け直したら、
/// 記録は変えずに配車へ伝え直す（ログと画面で知らせる。R8 の #33。2026-12-21 にユーザーが決定）。
/// </summary>
/// <param name="Detail">伝えられなかったわけ。</param>
public sealed record TransferCompletionNotRelayed(EventMetadata Metadata, TransportId Transport, string Detail) : IIntegrationEvent;

/// <summary>
/// 装置の登録（Equipment）と、消耗品の設定がずれたまま残った（消耗品の設定を保存できず、登録を戻すのにも失敗した、など）。
/// 画面とログで知らせ、ユーザーが装置を設定し直すか消す（docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
public sealed record DeviceRegistrationDiverged(EventMetadata Metadata, DeviceSerialNumber Device, RegistrationDivergence Divergence) : IIntegrationEvent;

/// <summary>
/// ステーションの登録（Equipment）と、消耗品の設定がずれたまま残った（装置と同じ。画面とログで知らせ、ユーザーが設定し直すか消す）。
/// </summary>
public sealed record StationRegistrationDiverged(EventMetadata Metadata, StationSerialNumber Station, RegistrationDivergence Divergence) : IIntegrationEvent;

/// <summary>受け渡す相手（装置、ステーション）の登録と、消耗品の設定のずれ方。</summary>
public enum RegistrationDivergence
{
    /// <summary>加えるとき：登録だけに残った（消耗品の設定のない装置かステーション）。</summary>
    AddedWithoutSettings,

    /// <summary>変えるとき：登録（受け渡しパネル、装置の種類）だけが変わり、消耗品の設定は前のまま。</summary>
    ChangedWithoutSettings,

    /// <summary>消すとき：消耗品の設定は消えたが、登録から消せなかった（消耗品の設定のない装置かステーション）。</summary>
    RemovedSettingsOnly,
}

/// <summary>消耗品の搬送を頼めずに、待っているわけ。</summary>
public enum TransportWaitReason
{
    /// <summary>回収するもの、または積んだまま止まった AGV のものを返すステーションに、どこも行けない。</summary>
    ReturnStationUnreachable,

    /// <summary>指名した消耗品が、装置へ行けないステーションにある。</summary>
    DesignatedStationUnreachable,

    /// <summary>
    /// 積んだまま止まった AGV のものの種類（1種類でも、種類の違うものが混ざっていても）を、すべて扱うステーションがない（返す先を決められない。
    /// 2026-12-10 に推奨で決定）。
    /// </summary>
    NoStationForAllKinds,

    /// <summary>装置から回収する消耗品の種類を扱うステーションがなく、返すステーションを決められない（2026-12-10 に推奨で決定。扱うステーションはあるが行けないときは <see cref="ReturnStationUnreachable"/>）。</summary>
    NoStationForKind,

    /// <summary>積んだまま止まった AGV が、どこで止まるかわからないので、配車が搬送を断った（位置がわかるまで、積んだまま待つ。2026-12-17）。</summary>
    HoldingAgvStopUnknown,
}

/// <summary>
/// 消耗品の搬送（回収する、積んだまま止まったものを返す、指名したものを届ける）を頼めずに、待っている
/// （消耗品とわけごとに、待ちはじめたときに1回。画面で知らせる）。
/// </summary>
public sealed record ConsumableTransportWaiting(EventMetadata Metadata, IReadOnlyList<ConsumableId> Consumables, TransportWaitReason Reason) : IIntegrationEvent;

/// <summary>
/// ストッカーに空きがなく、空きを作る回収もないので、不足している消耗品を届けられない（装置ごとに、詰まりはじめたときに1回。画面で知らせる。
/// 詰まりを解くのは装置や運用の責務。2026-12-05 に決定）。
/// </summary>
public sealed record StockerJammed(EventMetadata Metadata, DeviceSerialNumber Device, IReadOnlyList<LackingVariety> Lacking) : IIntegrationEvent;

/// <summary>プレートの搬送を頼めずに、待っているわけ。</summary>
public enum PlateWaitReason
{
    /// <summary>プレートを運ぶキャリアの種類を、まだ決めていない。</summary>
    CarrierNotSet,

    /// <summary>積んだまま止まった AGV から、届け先にも、出したステーションにも行けない。</summary>
    HeldPlateUnreachable,

    /// <summary>回収するプレートを返すステーションに、どこも行けない。</summary>
    ReturnStationUnreachable,

    /// <summary>回収するプレートの消耗品の種類を扱うステーションがなく、返すステーションを決められない（2026-12-10 に、実際に出る場面に合わせて名前を直した）。
    /// 載っている種類がわからず、そのプレートの種類を使う消耗品の種類をすべて扱うステーションがないときも、このわけ（2026-12-10）。</summary>
    NoStationForKind,

    /// <summary>回収するプレートから、加工部に取り込んでいる消耗品がある（すべてプレートに戻るまで、回収を頼まない）。</summary>
    ItemsInProcessing,

    /// <summary>置き場所が「確かめてください」（プレートが所在不明になった）。人が装置の画面で確かめて解くまで、プレートを頼まない（2026-12-11 に決定）。</summary>
    PlaceNeedsCheck,

    /// <summary>プレートを積んだまま止まった AGV が、どこで止まるかわからないので、配車が搬送を断った（位置がわかるまで、積んだまま待つ。2026-12-17）。</summary>
    HoldingAgvStopUnknown,
}

/// <summary>
/// 置き場所のプレートの搬送（届ける、回収する、積んだまま止まったものを届けるか返す）を頼めずに、待っている
/// （置き場所とわけごとに、待ちはじめたときに1回。画面で知らせる）。
/// </summary>
public sealed record PlateTransportWaiting(EventMetadata Metadata, DeviceSerialNumber Device, int Place, PlateWaitReason Reason) : IIntegrationEvent;

/// <summary>
/// 置き場所に届けるプレートが、どのステーションでも作れない（足りなくなったときに1回。画面で知らせる）。
/// 空のプレートの不足も、画面で知らせるだけで、上位システムへは送らない（domain/host-link.md「上位システムとの連携」。2026-12-17 に決定）。
/// </summary>
/// <param name="PlateType">届けるプレートの種類（空のプレートが足りないのは、この種類）。</param>
public sealed record PlateShortageNoticed(EventMetadata Metadata, DeviceSerialNumber Device, int Place, PlateTypeId PlateType, PlateLack Lack) : IIntegrationEvent;

/// <summary>ステーションが知らせてきた、プレートに載せた消耗品が、頼んだ品種や個数と合わない（知らせを正として届ける。画面で知らせる）。</summary>
/// <param name="Made">載せたと知らせてきた消耗品。</param>
public sealed record PlateContentsMismatched(EventMetadata Metadata, PlateRequestId Request, StationSerialNumber Station, IReadOnlyList<ConsumableId> Made) : IIntegrationEvent;
