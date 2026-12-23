using FlowHub.BuildingBlocks.Contracts;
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
    public abstract bool CanLoad(WorkLocation location);

    /// <summary>
    /// その所在のワークが、この相手のところにあって積めるか（加工の段階を知らない、上位の頼みの搬送のため。装置の上なら、加工中でも加工が終わっていてもよい。
    /// 要確認のワークは積ませない）。
    /// </summary>
    public abstract bool CanLoadWhenDirectedByHost(WorkLocation location);

    /// <summary>この相手のところから出るワークの形（装置は出す形、ローダーは入庫する形）。ワークの設定がなければ null。</summary>
    public abstract WorkForm? FormLeaving(
        IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> devices, IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> loaders);

    /// <summary>受け渡しの許可を出す相手（Equipment の受け渡しの窓口へ渡す形）。</summary>
    public abstract TransferPartner Partner();

    /// <summary>
    /// そのワークが、この相手を使うか（この相手のところにいる、戻る予定、行く予定）。使うワークがあるあいだは、この相手を消したり、形を変えたり、
    /// ワークの設定を外したりしない（docs/domain/system.md「ワークを使っているローダーと装置の設定」）。
    /// </summary>
    /// <param name="reserved">そのワークが予約した運ぶ先（なければ null）。</param>
    /// <param name="counting">
    /// 数え方。予定も数える（このシステムが運ぶ先を決めるとき）なら、戻る予定と行く予定も数える。今あるものと運んでいる途中だけ（上位が運ぶ先を決めるとき）なら、
    /// この相手のところにいるワークと、予約した運ぶ先だけを数える（運んでいる途中の搬送先は、<see cref="WorkLedgerSnapshot.Uses"/> が、記録ぜんたいで数える）。
    /// </param>
    public bool IsUsedBy(WorkRecord work, WorkAcceptor? reserved, WorkUsageCounting counting)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(counting);
        return (reserved is not null && Of(reserved) == this)
            || IsAt(work.Location)
            || counting switch
            {
                WorkUsageCounting.CountingPlans => IsPlannedFor(work),
                WorkUsageCounting.CountingPresence => false,
                _ => throw new ArgumentOutOfRangeException(nameof(counting), counting, "知らない、使っているの数え方です。"),
            };
    }

    /// <summary>その所在のワークが、この相手のところにいるか（加工の段階によらない）。</summary>
    private protected abstract bool IsAt(WorkLocation location);

    /// <summary>ワークの記録（入庫したローダー、写したレシピ）から見て、そのワークが、これからこの相手を使う予定か（戻る予定、行く予定）。</summary>
    private protected abstract bool IsPlannedFor(WorkRecord work);

    /// <summary>装置：降ろしたら加工中。積めるのは、加工が終わったワーク。</summary>
    private sealed record DeviceAcceptorKind(DeviceSerialNumber Device) : AcceptorKind
    {
        public override string Correlation => CorrelationIds.Of("device", Device);

        private protected override bool IsAt(WorkLocation location) => location is OnDevice { Device: var at } && at == Device;

        /// <summary>レシピのまだ終わっていない工程に、この装置があるか（行く予定）。</summary>
        private protected override bool IsPlannedFor(WorkRecord work) =>
            work.Stage is WorkDesignated designated && designated.Recipe.Steps.Skip(designated.CompletedSteps).Any(step => step.Devices.Any(d => d.Device == Device));

        public override WorkLocation Delivered() => new OnDevice(Device, DeviceWorkPhase.Processing);

        public override bool CanLoad(WorkLocation location) => location is OnDevice { Device: var at, Phase: DeviceWorkPhase.Finished } && at == Device;

        public override bool CanLoadWhenDirectedByHost(WorkLocation location) =>
            location is OnDevice { Device: var at, Phase: DeviceWorkPhase.Processing or DeviceWorkPhase.Finished } && at == Device;

        public override WorkForm? FormLeaving(
            IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> devices, IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> loaders) =>
            devices.TryGetValue(Device, out var setting) ? setting.Output : null;

        public override TransferPartner Partner() => TransferPartner.Device(Device);
    }

    /// <summary>ローダー：降ろしたら出庫した（ローダーの上）。積めるのは、ローダーの上のワーク。</summary>
    private sealed record LoaderAcceptorKind(LoaderSerialNumber Loader) : AcceptorKind
    {
        public override string Correlation => CorrelationIds.Of("loader", Loader);

        private protected override bool IsAt(WorkLocation location) => location is OnLoader { Loader: var at } && at == Loader;

        /// <summary>
        /// このローダーから入庫した（出庫は入庫したローダーへ戻す。戻る予定）か。
        /// 入庫のもとが装置のワークは、戻るローダーを持たない。
        /// </summary>
        private protected override bool IsPlannedFor(WorkRecord work) =>
            work.EntrySource switch
            {
                EnteredAtLoader { SerialNumber: var entered } => entered == Loader,
                ReportedOnDevice => false,
                _ => throw new InvalidOperationException($"知らない、入庫のもとです（{work.EntrySource}）。"),
            };

        public override WorkLocation Delivered() => new OnLoader(Loader);

        public override bool CanLoad(WorkLocation location) => location is OnLoader { Loader: var at } && at == Loader;

        public override bool CanLoadWhenDirectedByHost(WorkLocation location) => CanLoad(location);

        public override WorkForm? FormLeaving(
            IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> devices, IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> loaders) =>
            loaders.TryGetValue(Loader, out var setting) ? setting.Input : null;

        public override TransferPartner Partner() => TransferPartner.Loader(Loader);
    }
}
