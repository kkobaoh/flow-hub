using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>
/// ローダーの登録（Equipment）と、ワークの設定がずれたまま残った（設定を保存できず、登録を戻すのにも失敗した、など）。
/// 画面とログで知らせ、ユーザーがローダーを設定し直すか消す。
/// </summary>
public sealed record LoaderRegistrationDiverged(EventMetadata Metadata, LoaderSerialNumber Loader, LoaderDivergence Divergence) : IIntegrationEvent;

/// <summary>ローダーの登録と、ワークの設定のずれ方。</summary>
public enum LoaderDivergence
{
    /// <summary>加えるとき：登録だけに残った（設定のないローダー）。</summary>
    AddedWithoutSettings,

    /// <summary>変えるとき：登録（受け渡しパネル）だけが変わり、設定は前のまま。</summary>
    ChangedWithoutSettings,

    /// <summary>消すとき：設定は消えたが、登録から消せなかった（設定のないローダー）。</summary>
    RemovedSettingsOnly,
}

/// <summary>入庫したワークに、仮の ID を付けた（読めない、同じ ID がある）。画面とログで知らせ、人が本当の ID に直す。</summary>
public sealed record WorkGivenTemporaryId(EventMetadata Metadata, WorkId Work, LoaderSerialNumber Loader, TemporaryIdReason Reason) : IIntegrationEvent;

/// <summary>
/// 人が、仮の ID を本当の ID に直した（保存してから出す）。上位との連携は、上位へ報告し、上位とつなぐインテグレーテッドなら、
/// 入庫の前に覚えた新しい ID の指定を当てる（2026-12-16）。
/// </summary>
/// <param name="Number">ワークの、変わらない内部の番号。</param>
/// <param name="Temporary">直す前の仮の ID。</param>
/// <param name="Actual">直したあとの本当の ID。</param>
public sealed record WorkTemporaryIdReplaced(EventMetadata Metadata, WorkNumber Number, WorkId Temporary, WorkId Actual) : IIntegrationEvent;

/// <summary>ワークの所在がわからなくなった（運ばない。画面で知らせ、人が確かめて直すか取り除く。基本の原則2・5）。</summary>
public sealed record WorkLost(EventMetadata Metadata, WorkId Work, WorkLostReason Reason) : IIntegrationEvent;

/// <summary>受け渡しの完了で、約束と違うワークの ID が届いた（約束したワークは所在不明にした）。</summary>
public sealed record WorkTransferMismatched(EventMetadata Metadata, TransportId Transport, WorkId Expected, WorkId Reported) : IIntegrationEvent;

/// <summary>配車から許可を頼まれたが、システムの記録と合わないので、許可を出さなかった（搬送は受け渡し待ちのまま止まる。人が確かめる）。</summary>
/// <param name="Cargo">運ぶもの（記録にあるワークなら、その今の ID。記録から外したワークなら、外したときの ID に「（記録から外した）」を添えたもの。どちらでもなければ、頼まれた運ぶものの参照を文字のまま）。</param>
/// <param name="Partner">頼まれた受け渡しの相手の参照。</param>
public sealed record WorkTransferNotGranted(EventMetadata Metadata, TransportId Transport, string Cargo, string Partner, WorkTransferRefusal Reason) : IIntegrationEvent;

/// <summary>ワークの受け渡しの許可を出さなかったわけ。</summary>
public enum WorkTransferRefusal
{
    /// <summary>運ぶものがワーク1個でないか、受け渡しの相手が装置かローダーでない。</summary>
    RequestUnreadable,

    /// <summary>そのワークがない（取り除いた、など）。</summary>
    WorkNotFound,

    /// <summary>そのワークが、受け渡しの相手のところ（積むときは装置かローダー、降ろすときはその搬送の AGV の中）にない。</summary>
    WorkNotThere,
}

/// <summary>装置かローダーへ、ワークの受け渡しの許可を送れなかった（届いたかわからないので、送り直さない。基本の原則3）。</summary>
public sealed record WorkTransferGrantFailed(EventMetadata Metadata, TransportId Transport, WorkId Work, string Partner, string Error) : IIntegrationEvent;

/// <summary>ワークを記録から外した（ローダーから取り出された、人が取り除いた）。ワークの搬送計画は、積む前の搬送を取りやめる。</summary>
/// <param name="Number">外したワークの、変わらない内部の番号（ワークの搬送計画は、これで頼んだ搬送を探す）。</param>
/// <param name="LastLocation">外す前の所在（AGV の中なら、積んだあとなので、搬送は取りやめない）。</param>
public sealed record WorkRemoved(EventMetadata Metadata, WorkId Work, WorkNumber Number, WorkLocation LastLocation, WorkRemovalCause Cause) : IIntegrationEvent;

/// <summary>ワークを記録から外したきっかけ。</summary>
public enum WorkRemovalCause
{
    /// <summary>ローダーの「取り出された」。</summary>
    TakenOut,

    /// <summary>人が画面で「取り除いた」。</summary>
    RemovedByUser,
}

/// <summary>ローダーの「取り出された」が、そのローダーの上にないワークについて届いた（記録は変えない。画面で知らせる）。</summary>
public sealed record TakenOutMismatched(EventMetadata Metadata, LoaderSerialNumber Loader, WorkId Work) : IIntegrationEvent;

/// <summary>
/// 装置の「加工が終わった」が、記録と合わないワーク（記録にない、その装置の上にない）について届いた（記録は変えない。画面とログに知らせる。2026-12-21）。
/// 重なって届いた（もう加工が終わったとしてある）ときは出さない。
/// </summary>
/// <param name="Result">記録と合わなかったわけ（<see cref="ProcessingFinishedResult.WorkNotFound"/> か <see cref="ProcessingFinishedResult.WorkNotOnDevice"/>）。</param>
public sealed record ProcessingFinishedMismatched(EventMetadata Metadata, DeviceSerialNumber Device, WorkId Work, ProcessingFinishedResult Result) : IIntegrationEvent;

/// <summary>登録がないか、ワークの設定がないローダーから「入庫した」が届いた（記録は作らない。画面とログに知らせる。2026-12-21）。</summary>
/// <param name="Read">ローダーが読んだワークの ID（読めなかったこともある）。</param>
public sealed record WorkEntryFromUnknownLoader(EventMetadata Metadata, LoaderSerialNumber Loader, ReadWorkId Read) : IIntegrationEvent;

/// <summary>
/// 許可を出して完了を待っている搬送に、同じ受け渡しの許可がもう一度頼まれた（2回は出さない。基本の原則3。画面とログに知らせる。2026-12-21）。
/// </summary>
/// <param name="Work">許可で伝えたワークの ID。</param>
/// <param name="Endpoint">頼まれた受け渡しの相手。</param>
public sealed record WorkTransferPermissionRepeated(EventMetadata Metadata, TransportId Transport, WorkId Work, string Endpoint) : IIntegrationEvent;

/// <summary>
/// 装置の「受け入れできる」を、持てる数の空きがないはずなのに受けた（知らせを正として覚えた。食い違いを画面で知らせる。基本の原則4・5）。
/// </summary>
/// <param name="Held">装置の上のワークと、届ける途中（予約した）ワークの数。</param>
public sealed record DeviceAcceptanceOverCapacity(EventMetadata Metadata, DeviceSerialNumber Device, int Held, int Capacity) : IIntegrationEvent;

/// <summary>加工のリクエストを断られたか、返事がなかったか、出せなかった（ワークを装置の上で要確認にした。記録がなければ、知らせるだけ。自動で出し直さない）。</summary>
/// <param name="Detail">装置が返したわけ、または送れなかったわけ。</param>
public sealed record ProcessingRequestFailed(EventMetadata Metadata, DeviceSerialNumber Device, WorkId Work, ProcessingFailure Failure, string Detail) : IIntegrationEvent;

/// <summary>加工のリクエストがうまくいかなかったわけ。</summary>
public enum ProcessingFailure
{
    /// <summary>装置が断った。</summary>
    Refused,

    /// <summary>返事がなかった（時間切れ、通信できない）。届いたかわからない。</summary>
    NoReply,

    /// <summary>
    /// 降ろしたあと、リクエストを出す前に、ワークの記録がなくなった（人が消したなど）か、今の工程にその装置がない。
    /// リクエストは出していない（2026-12-21）。
    /// </summary>
    WorkMissing,
}

/// <summary>
/// 運ぶのを待っているワークか、「受け入れできる」の知らせが変わった（知らせを受けた、加工が終わった、指定した、優先度を変えた、予約を解いた、など）。
/// ワークを運ぶキャリアの種類を決めたときも出す（決めるまで運べなかったワークを、運べるようになったかもしれないため）。
/// ワークの搬送計画が、運ぶ先と運ぶワークを選び直すきっかけにする。
/// </summary>
public sealed record WorkWaitingChanged(EventMetadata Metadata) : IIntegrationEvent;

/// <summary>
/// ワークの所在が変わった（積んだ、降ろした、所在不明にした、人が直した、など。記録に加えたときと、記録から外したときは出さない。外したことは <see cref="WorkRemoved"/>）。
/// 上位システムへの報告のもとにする（docs/domain/host-link.md「上位への報告」）。
/// </summary>
/// <param name="Work">今の ID。</param>
/// <param name="Number">変わらない内部の番号。</param>
public sealed record WorkLocationChanged(EventMetadata Metadata, WorkId Work, WorkNumber Number, WorkLocation Before, WorkLocation After) : IIntegrationEvent;

/// <summary>ローダーに、置ける数より多いワークが入庫した（知らせを正として受け付けた。食い違いを画面で知らせる）。</summary>
public sealed record LoaderOverfilled(EventMetadata Metadata, LoaderSerialNumber Loader, int Count, int Capacity) : IIntegrationEvent;
