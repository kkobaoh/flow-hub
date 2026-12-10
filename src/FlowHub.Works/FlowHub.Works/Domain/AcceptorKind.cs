using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>
/// ワークを受け入れる相手（<see cref="WorkAcceptor"/>）の種類ごとの扱い（副作用のない計算）。
/// 受け入れる相手の種類（装置、ローダー。置き場が決まれば置き場も）を足すときは、このファイルだけを直す（<see cref="Of"/> と <see cref="FromEndpoint"/> に1つずつ足し、種類の型を1つ足す）。
/// </summary>
internal abstract record AcceptorKind
{
    private AcceptorKind()
    {
    }

    /// <summary>受け入れる相手の種類。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない種類の相手のとき。</exception>
    public static AcceptorKind Of(WorkAcceptor acceptor) => acceptor switch
    {
        DeviceAcceptor { SerialNumber: var device } => new DeviceAcceptorKind(device),
        LoaderAcceptor { SerialNumber: var loader } => new LoaderAcceptorKind(loader),
        _ => throw new ArgumentOutOfRangeException(nameof(acceptor), acceptor, "知らない、受け入れる相手です。"),
    };

    /// <summary>受け渡しの相手の参照（<c>device:…</c>、<c>loader:…</c>）から、受け入れる相手を読む（ワークを受け渡す相手でなければ null）。</summary>
    public static WorkAcceptor? FromEndpoint(string endpoint) =>
        TransferPartnerReference.TryParseDevice(endpoint, out var device) ? WorkAcceptor.Device(device)
        : TransferPartnerReference.TryParseLoader(endpoint, out var loader) ? WorkAcceptor.Loader(loader)
        : null;

    /// <summary>この相手についての知らせの、一連の流れの ID。</summary>
    public abstract string Correlation { get; }

    /// <summary>この相手に降ろしたあとの、ワークの所在。</summary>
    public abstract WorkLocation Delivered();

    /// <summary>その所在のワークを、この相手のところから積めるか（相手のところで、取りに来るのを待っているか）。</summary>
    public abstract bool HoldsToLoad(WorkLocation location);

    /// <summary>受け渡しの許可を出す相手（Equipment の受け渡しの窓口へ渡す形）。</summary>
    public abstract TransferPartner Partner();

    /// <summary>装置：降ろしたら加工中。積めるのは、加工が終わったワーク。</summary>
    private sealed record DeviceAcceptorKind(DeviceSerialNumber Device) : AcceptorKind
    {
        public override string Correlation => $"device:{Device}";

        public override WorkLocation Delivered() => new OnDevice(Device, DeviceWorkPhase.Processing);

        public override bool HoldsToLoad(WorkLocation location) => location is OnDevice { Device: var at, Phase: DeviceWorkPhase.Finished } && at == Device;

        public override TransferPartner Partner() => TransferPartner.Device(Device);
    }

    /// <summary>ローダー：降ろしたら出庫した（ローダーの上）。積めるのは、ローダーの上のワーク。</summary>
    private sealed record LoaderAcceptorKind(LoaderSerialNumber Loader) : AcceptorKind
    {
        public override string Correlation => $"loader:{Loader}";

        public override WorkLocation Delivered() => new OnLoader(Loader);

        public override bool HoldsToLoad(WorkLocation location) => location is OnLoader { Loader: var at } && at == Loader;

        public override TransferPartner Partner() => TransferPartner.Loader(Loader);
    }
}
