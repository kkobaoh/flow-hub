using FlowHub.Equipment.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>ワークの記録を、人の操作か上位の知らせで直す口（仮の ID、取り除いた、所在の手直し、まだ知らないワークを記録する）。</summary>
public interface IWorkRecordDesk
{
    /// <summary>仮の ID を、本当の ID に直す。</summary>
    Task<WorkChangeResult> ReplaceTemporaryIdAsync(WorkId temporary, WorkId actual, CancellationToken cancellationToken);

    /// <summary>人が取り除いたワークを、記録から外す。</summary>
    Task<WorkChangeResult> RemoveAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>
    /// 異常のワーク（所在不明、AGV の中、装置の上で要確認）の所在と、終わった工程の数を、人が直す（形は所在に合わせる。予約は解き、レシピの続きから運ぶ）。
    /// </summary>
    /// <param name="location">ローダーの上（<see cref="OnLoader"/>）か、装置の上で加工中・加工が終わった（<see cref="OnDevice"/>）。</param>
    /// <exception cref="ArgumentException">ほかの所在（要確認、AGV の中、所在不明）を渡したとき。</exception>
    Task<LocationCorrectionResult> CorrectLocationAsync(WorkId work, WorkLocation location, int completedSteps, CancellationToken cancellationToken);

    /// <summary>
    /// 異常のワーク（所在不明、AGV の中、装置の上で要確認）の所在だけを、人が直す（上位の頼みで運ぶワーク。レシピを持たないので、進み具合は見ず、変えない）。
    /// 所在は、ローダーの上か、装置の上で加工中にする（加工の段階は知らないので、上位の頼みで降ろしたときと同じ）。形は、次に運ぶときの搬送元の形
    /// （装置は出す形、ローダーは入庫する形）に合わせ、予約は解く。所在が変わったことは <see cref="WorkLocationChanged"/> で知らせる（上位への報告のもと）。
    /// </summary>
    /// <param name="place">今あるところ（ローダーか装置）。</param>
    /// <returns>
    /// <see cref="LocationCorrectionResult.Corrected"/>、<see cref="LocationCorrectionResult.WorkNotFound"/>、<see cref="LocationCorrectionResult.NotAbnormal"/>、
    /// <see cref="LocationCorrectionResult.PlaceNotConfigured"/> のどれか。
    /// </returns>
    Task<LocationCorrectionResult> CorrectPlaceAsync(WorkId work, WorkAcceptor place, CancellationToken cancellationToken);

    /// <summary>
    /// 上位が「この装置の上にある」と知らせた、まだ知らないワークを記録する（上位と連携しているとき。docs/domain/host-link.md「上位からの搬送の頼み」）。
    /// 形は装置の出す形、所在は装置の上（加工の段階は知らないので、加工中のまま持つ）、入庫のもとはその装置。
    /// </summary>
    Task<FoundOnDeviceResult> ReportFoundOnDeviceAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken);

    /// <summary>
    /// 上位が「このローダーの上にある」と知らせた、まだ知らないワークを記録する（上位と連携しているとき。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
    /// ローダーの「入庫した」と同じ記録（形はローダーの入庫する形、入庫のもとはそのローダー）を作るが、仮の ID は付けず、置ける数は見ず、超えても知らせない。
    /// </summary>
    Task<FoundOnLoaderResult> ReportFoundOnLoaderAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken);
}
