using FlowHub.Routing;
using FlowHub.Routing.Contracts;

namespace FlowHub.Traffic.Contracts;

/// <summary>
/// 起動するときに交通整理へ登録する AGV（AGV と、その種類の動きの速さ）。
/// </summary>
/// <param name="CanTravelSpecialTransfer">その種類が、特殊消耗品受け渡しパネルを走れるか。</param>
public sealed record AgvConfiguration(AgvSerialNumber Id, MotionProfile Motion, bool CanTravelSpecialTransfer = false);

/// <summary>
/// 交通整理が持つ、AGV の種類の設定。
/// </summary>
/// <param name="Id">種類の ID（AGV が使う種類を指す。あとから変えない）。</param>
/// <param name="Name">画面に出す名前（いつでも変えられる。ほかの種類と同じ名前は付けられない）。</param>
/// <param name="CanTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。</param>
public sealed record AgvTypeSettings(string Id, string Name, MotionProfile Motion, bool CanTravelSpecialTransfer);

/// <summary>交通整理に登録してある AGV と、使う AGV の種類。</summary>
/// <param name="Type">使う種類（自動で登録して、まだ決まっていないこともある）。</param>
public sealed record TrafficAgvRegistration(AgvSerialNumber Id, AgvTypeChoice Type);

/// <summary>AGV が使う種類が決まっているか。</summary>
public abstract record AgvTypeChoice
{
    /// <summary>自動で登録して、まだ決まっていない。</summary>
    public static AgvTypeChoice Undecided { get; } = new AgvTypeUndecided();

    public static AgvTypeChoice Of(string typeId) => new AgvTypeChosen(typeId);
}

/// <summary>自動で登録して、まだ決まっていない。</summary>
public sealed record AgvTypeUndecided : AgvTypeChoice;

/// <summary>使う種類。</summary>
public sealed record AgvTypeChosen : AgvTypeChoice
{
    public AgvTypeChosen(string TypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(TypeId);
        this.TypeId = TypeId;
    }

    public string TypeId { get; }
}

/// <summary>AGV の種類を保存した結果。断ったときは、何も変えていない。</summary>
public enum AgvTypeSaveResult
{
    Saved,

    /// <summary>その ID の種類は、もうある（加えるとき）。</summary>
    IdTaken,

    /// <summary>その名前の種類は、もうある。</summary>
    NameTaken,

    /// <summary>その ID の種類はない（変えるとき）。</summary>
    NotFound,
}

/// <summary>AGV の種類を消した結果。断ったときは、何も変えていない。</summary>
public enum AgvTypeDeleteResult
{
    Deleted,

    NotFound,

    /// <summary>その種類を使う AGV がある。</summary>
    InUse,
}

/// <summary>
/// 交通整理の登録（AGV の種類と AGV）。ID や名前の重なりを断り、使っている種類は消さない。
/// </summary>
public interface ITrafficRegistry
{
    /// <summary>構成のデータ（AGV の種類も AGV も）が、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>AGV の種類を登録する。特殊消耗品受け渡しパネルは、走れないとする。</summary>
    Task AddAgvTypeAsync(string id, MotionProfile motion, CancellationToken cancellationToken);

    /// <summary>AGV の種類を登録する（名前は ID と同じにする。初期データから入れるとき）。</summary>
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。</param>
    /// <exception cref="InvalidOperationException">同じ ID か同じ名前の種類が、もうあるとき。</exception>
    Task AddAgvTypeAsync(string id, MotionProfile motion, bool canTravelSpecialTransfer, CancellationToken cancellationToken);

    /// <summary>AGV の種類を加える。同じ ID か同じ名前の種類があれば、断る。</summary>
    Task<AgvTypeSaveResult> AddAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>AGV の種類の名前と値を変える（ID は変えない）。ほかの種類と同じ名前なら、断る。</summary>
    Task<AgvTypeSaveResult> UpdateAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>AGV の種類を消す。使う AGV があれば、断る。</summary>
    Task<AgvTypeDeleteResult> DeleteAgvTypeAsync(string id, CancellationToken cancellationToken);

    /// <summary>AGV の種類（ID の順）。</summary>
    Task<IReadOnlyList<AgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken);

    /// <summary>登録してある AGV と、使う種類（ID の順）。</summary>
    Task<IReadOnlyList<TrafficAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken);

    /// <summary>その種類を使う AGV（ID の順）。</summary>
    Task<IReadOnlyList<AgvSerialNumber>> AgvsOfTypeAsync(string typeId, CancellationToken cancellationToken);

    /// <summary>AGV を登録する。種類は、先に登録しておく。コントロールステータスは、切り離しから始める。</summary>
    /// <exception cref="InvalidOperationException">種類が登録されていないとき。</exception>
    Task AddAgvAsync(AgvSerialNumber id, string typeId, CancellationToken cancellationToken);

    /// <summary>AGV の種類を変える（種類が決まっていなかった AGV に入れるときも）。</summary>
    /// <exception cref="InvalidOperationException">AGV か種類が登録されていないとき。</exception>
    Task SetAgvTypeAsync(AgvSerialNumber id, string typeId, CancellationToken cancellationToken);

    /// <summary>AGV の登録を消す（コマンドの番号は消さず、登録し直したら続きから数える）。登録されていなければ、何もしない。</summary>
    Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>登録されている AGV を、種類の動きの速さと一緒に読む（種類が決まっている AGV だけ。ID の順）。</summary>
    Task<IReadOnlyList<AgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 交通整理が残すもの。AGV の種類と AGV の登録、AGV ごとの次に付けるコマンドの番号とコントロールステータスと走行（位置、予約、渡した区間）。
/// 組み立てが、登録の窓口として使い、交通整理の窓口（TrafficService）に残す先として渡す。
/// </summary>
public interface ITrafficStore : ITrafficRegistry, ICommandNumberStore, IControlStatusStore, IAgvAutoRegistrationStore, IAgvTravelStore;
