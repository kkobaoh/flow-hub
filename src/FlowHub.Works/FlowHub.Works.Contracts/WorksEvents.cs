using FlowHub.BuildingBlocks.Contracts;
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
/// 運ぶのを待っているワークか、「受け入れできる」の知らせが変わった（知らせを受けた、加工が終わった、指定した、優先度を変えた、予約を解いた、など）。
/// ワークの搬送計画が、運ぶ先と運ぶワークを選び直すきっかけにする。
/// </summary>
public sealed record WorkWaitingChanged(EventMetadata Metadata) : IIntegrationEvent;

/// <summary>ローダーに、置ける数より多いワークが入庫した（知らせを正として受け付けた。食い違いを画面で知らせる）。</summary>
public sealed record LoaderOverfilled(EventMetadata Metadata, LoaderSerialNumber Loader, int Count, int Capacity) : IIntegrationEvent;
