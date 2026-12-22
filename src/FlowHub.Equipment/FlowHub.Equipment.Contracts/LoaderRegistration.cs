using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Contracts;

/// <summary>ローダーの登録。入庫する形・出庫する形・置ける数は、ワークの管理が持つ。</summary>
/// <param name="SerialNumber">ローダーのシリアルナンバー（変えられない）。</param>
/// <param name="TransferPanel">受け渡しパネル。</param>
public sealed record LoaderRegistration(LoaderSerialNumber SerialNumber, PanelId TransferPanel);

/// <summary>ローダーを探した結果。</summary>
public abstract record LoaderLookup
{
    private protected LoaderLookup()
    {
    }

    /// <summary>登録していない（または、ローダーの登録につないでいない）。</summary>
    public static LoaderLookup Unknown { get; } = new UnknownLoader();
}

/// <summary>登録してあるローダー。</summary>
public sealed record RegisteredLoader : LoaderLookup
{
    internal RegisteredLoader(LoaderRegistration registration)
    {
        Registration = registration;
    }

    public LoaderRegistration Registration { get; }
}

/// <summary>登録していないローダー。</summary>
public sealed record UnknownLoader : LoaderLookup
{
    internal UnknownLoader()
    {
    }
}

/// <summary>ローダーの登録を読む窓口（ワークの管理が、ローダーの受け渡しパネルを知るために使う）。</summary>
public interface ILoaderDirectory
{
    /// <summary>登録してあるローダー（シリアルナンバーの順）。</summary>
    IReadOnlyList<LoaderRegistration> ListLoaders();

    LoaderLookup Find(LoaderSerialNumber loader);
}

/// <summary>
/// ローダーの登録を、動いている間に加える・変える・消す窓口。そのローダーが使われているかは、ここでは確かめない（呼ぶ側が確かめる）。
/// </summary>
public interface ILoaderRegistry : ILoaderDirectory
{
    /// <summary>ローダーを加える。</summary>
    /// <param name="availablePanels">使ってよい受け渡しパネル（公開中のマップの受け渡しパネル）。ほかの装置とローダーが使っているかは、ここで確かめる。</param>
    Task<RegistrationResult> AddAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>受け渡しパネルを変える。変えるときだけ確かめる。</summary>
    Task<RegistrationResult> UpdateAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken);

    /// <summary>ローダーを消す。</summary>
    Task<RegistrationResult> RemoveAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);
}

