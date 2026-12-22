using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 外の相手（装置・ステーション・上位システム・ワークを扱う装置とローダー）の組。組み立ては、ポートの実装をここからだけ受け取る。
/// </summary>
/// <remarks>
/// 本物の通信ができるまでは、仮の相手の組（<see cref="SimulatedPartners"/>）を使う。本物ができたら、組を差し替える
/// （<see cref="FlowHubSystem"/> の StartAsync に、組を作る関数を渡す）。
/// </remarks>
internal interface IExternalPartners : IDisposable
{
    /// <summary>受け渡しの許可を出す相手（装置、ステーション、ローダー）。</summary>
    ITransferGateway Transfers { get; }

    /// <summary>ステーション。</summary>
    IStationGateway Stations { get; }

    /// <summary>上位システム。</summary>
    IUpstreamGateway Upstream { get; }

    /// <summary>ワークを扱う装置への加工のリクエスト。</summary>
    IWorkProcessingGateway WorkProcessing { get; }

    /// <summary>相手からの知らせを渡す先と、知らせたあとの後始末をつなぐ（知らせる先は、相手のポートを受け取って作るので、あとからつなぐ）。</summary>
    void Attach(ExternalPartnerTargets targets);

    /// <summary>組み立てを終えて、運転状態を停止にしたあとに呼ぶ（起動したときの知らせを出すなど）。</summary>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>知らせる時刻が来た知らせを、知らせ終えるまで待つ（時刻を手で進めるとき）。</summary>
    Task WhenIdleAsync();

    /// <summary>
    /// 画面で、ステーションの空のプレートが足りないと知らせた（外の相手には送らない。上位システムとやり取りするのは3つだけ）。
    /// 仮の相手の組では、知らせを見た人が、空のプレートを足すまねをする。
    /// </summary>
    Task NoticeEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType);
}

/// <summary>外の相手からの知らせを渡す先。</summary>
/// <param name="Consumables">消耗品の管理。</param>
/// <param name="Transfers">Equipment の受け渡しの窓口（受け渡しの完了を渡す）。</param>
/// <param name="Works">ワークの記録（読むだけ）。</param>
/// <param name="WorkSignals">ワークの、装置とローダーの知らせを受ける口。</param>
/// <param name="WorkSettings">ワークの設定（知らせる装置とローダーを決める）。</param>
/// <param name="AfterWork">知らせたあとの、組み立ての後始末。</param>
internal sealed record ExternalPartnerTargets(
    ConsumablesService Consumables,
    ITransferDesk Transfers,
    IWorkRecords Works,
    IWorkSignals WorkSignals,
    IWorkSettings WorkSettings,
    Func<CancellationToken, Task> AfterWork);
