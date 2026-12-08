using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Contracts;

/// <summary>ステーションの登録。扱う消耗品の種類などは、消耗品の管理が持つ。</summary>
/// <param name="SerialNumber">ステーションのシリアルナンバー（変えられない）。</param>
/// <param name="TransferPanel">受け渡しパネル。</param>
public sealed record StationRegistration(StationSerialNumber SerialNumber, PanelId TransferPanel);

/// <summary>ステーションを探した結果。</summary>
public abstract record StationLookup
{
    private protected StationLookup()
    {
    }

    /// <summary>登録していない（または、ステーションの登録につないでいない）。</summary>
    public static StationLookup Unknown { get; } = new UnknownStation();
}

/// <summary>登録してあるステーション。</summary>
public sealed record RegisteredStation : StationLookup
{
    internal RegisteredStation(StationRegistration registration)
    {
        Registration = registration;
    }

    public StationRegistration Registration { get; }
}

/// <summary>登録していないステーション。</summary>
public sealed record UnknownStation : StationLookup
{
    internal UnknownStation()
    {
    }
}

/// <summary>ステーションの登録を読む窓口（消耗品の管理が、ステーションの受け渡しパネルを知るために使う）。</summary>
public interface IStationDirectory
{
    /// <summary>登録してあるステーション（シリアルナンバーの順）。</summary>
    IReadOnlyList<StationRegistration> ListStations();

    StationLookup Find(StationSerialNumber station);
}

/// <summary>
/// ステーションの登録を、動いている間に加える・変える・消す窓口。そのステーションが使われているかは、ここでは確かめない（呼ぶ側が確かめる）。
/// </summary>
public interface IStationRegistry : IStationDirectory
{
    /// <summary>ステーションを加える。</summary>
    /// <param name="availablePanels">使ってよい受け渡しパネル（公開中のマップの受け渡しパネル）。ほかの装置とステーションが使っているかは、ここで確かめる。</param>
    Task<RegistrationResult> AddAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>受け渡しパネルを変える。変えるときだけ確かめる。</summary>
    Task<RegistrationResult> UpdateAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>ステーションを消す。</summary>
    Task<RegistrationResult> RemoveAsync(StationSerialNumber station, CancellationToken cancellationToken);
}

/// <summary>受け渡す相手（装置、ステーション、ローダー）の登録を読む窓口。</summary>
public interface IEquipmentDirectory : IDeviceDirectory, IStationDirectory, ILoaderDirectory;

/// <summary>
/// 受け渡す相手（装置、ステーション、ローダー）の登録。受け渡しパネルが、相手の間で重ならないことを、まとめて守る。
/// </summary>
public interface IEquipmentRegistry : IEquipmentDirectory, IDeviceRegistry, IStationRegistry, ILoaderRegistry;
