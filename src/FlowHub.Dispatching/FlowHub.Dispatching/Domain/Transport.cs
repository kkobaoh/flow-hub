using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 搬送の段階。届けるときも回収するときも同じ流れ。
/// </summary>
internal enum TransportStage
{
    Waiting,
    MovingToSource,
    LoweringAtSource,
    TransferringAtSource,
    RaisingAtSource,
    MovingToDestination,
    LoweringAtDestination,
    TransferringAtDestination,
    RaisingAtDestination,
    Completed,

    /// <summary>AGV が異常になったため中断した。</summary>
    Interrupted,

    /// <summary>中断した搬送をやり直す前に、下がっていたキャリアを上げる。</summary>
    RaisingForRetry,

    /// <summary>取りやめた（割り当て前、または割り当てたあと）。</summary>
    Canceled,
}

/// <summary>取りやめを頼んだ結果と、続けて頼むことや知らせること。</summary>
internal sealed record TransportCancelOutcome(TransportCancelResult Result, IReadOnlyList<TransportAction> Actions);

/// <summary>中断した搬送をやり直した・取りやめた結果と、続けて頼むことや知らせること。</summary>
internal sealed record InterruptedTransportOutcome(InterruptedTransportResult Result, IReadOnlyList<TransportAction> Actions);

/// <summary>
/// 知らせを受けた結果。
/// </summary>
/// <param name="Accepted">段階と合う知らせだったか。false のときは状態を変えていない（ログに残して画面で警告する）。</param>
/// <param name="Actions">続けて頼むことや知らせること。</param>
internal sealed record TransportEventResult(bool Accepted, IReadOnlyList<TransportAction> Actions);

/// <summary>積み荷の位置（搬送元にある、AGV に積んだ、搬送先に降ろした）。</summary>
internal enum CargoPosition
{
    /// <summary>まだ積んでいない（搬送元にある）。</summary>
    AtSource,

    /// <summary>搬送元で積み込んだ（AGV 自身が搬送元のときは、はじめから積んでいる）。</summary>
    OnAgv,

    /// <summary>搬送先で降ろした。</summary>
    Delivered,
}

/// <summary>中断の種類。</summary>
internal enum InterruptionKind
{
    /// <summary>やり直せる（受け渡しの途中ではない）。</summary>
    Retryable,

    /// <summary>
    /// 受け渡しの途中（許可を頼んで完了の通知がまだ、またはキャリアの上げ下げのコマンドを出したあと）に中断した。積んだか降ろしたかわからないので、やり直せない。
    /// あとから完了が届いたら、やり直せるに変わる。
    /// </summary>
    DuringTransfer,
}

/// <summary>中断したときの段階と、中断の種類（中断しているあいだだけ持つ）。</summary>
internal sealed record Interruption(TransportStage At, InterruptionKind Kind);

/// <summary>
/// 搬送を一時停止する理由。理由が1つでも残っていれば、次のコマンドを出さない。
/// </summary>
internal enum PauseReason
{
    /// <summary>AGV が緊急停止中。アラームクリアの完了で外れる。</summary>
    AgvStopped,

    /// <summary>システムの運転状態が停止。スタートで外れる。</summary>
    OperationStopped,
}

/// <summary>
/// 1回の搬送（1往復）。搬送の流れを1か所で進める状態遷移。
/// </summary>
internal sealed class Transport(TransportId id, TransportRequest request)
{
    private static readonly TransportEventResult Ignored = new(false, []);

    /// <summary>停止で動かした止める先に着いた（段階は変えず、何も頼まない）。</summary>
    private static readonly TransportEventResult Parked = new(true, []);

    /// <summary>中断しているあいだに届いた受け渡しの完了を記録した（段階と合う知らせ。中断したままなので、何も頼まない）。</summary>
    private static readonly TransportEventResult RecordedWhileInterrupted = new(true, []);

    /// <summary>運転状態の停止で、AGV を動かした止める先。動かしていなければ null。</summary>
    private PanelId? _parkedAt;

    private readonly HashSet<PauseReason> _pauses = [];

    /// <summary>一時停止中に、今の段階のコマンドを出さずにおいたか。</summary>
    private bool _commandDeferred;

    /// <summary>割り当てたあとに取りやめを頼まれた（受け渡しの途中なので、キャリアを上げたところで止まる）。</summary>
    private bool _cancelRequested;

    /// <summary>積み荷の位置。</summary>
    private CargoPosition _cargo = CargoPosition.AtSource;

    /// <summary>中断したときの段階と種類。中断していなければ null（段階が <see cref="TransportStage.Interrupted"/> のときだけ持つ）。</summary>
    private Interruption? _interruption;

    /// <summary>急ぎの搬送のために、AGV を外されたことがある（もう外さない）。</summary>
    private bool _released;

    public TransportId Id { get; } = id;

    public TransportRequest Request { get; } = request;

    /// <summary>頼まれた時刻（待ち行列に入れたとき。割り当てまでの時間を測るもと）。</summary>
    public DateTimeOffset RequestedAt { get; init; }

    public TransportStage Stage { get; private set; } = TransportStage.Waiting;

    public AgvSerialNumber? AssignedAgv { get; private set; }

    /// <summary>受け渡しの途中で中断していて、やり直せない（取りやめるだけ）。</summary>
    public bool InterruptedDuringTransfer => _interruption is { Kind: InterruptionKind.DuringTransfer } && _cargo != CargoPosition.Delivered;

    /// <summary>中断したときの段階。中断していなければ null。</summary>
    public TransportStage? InterruptedAt => _interruption?.At;

    /// <summary>搬送元で積み込んだか（搬送先で降ろしたあとも true）。</summary>
    private bool Loaded => _cargo != CargoPosition.AtSource;

    /// <summary>
    /// AGV を割り当てる。AGV を搬送元へ動かす。
    /// </summary>
    public IReadOnlyList<TransportAction> Assign(AgvSerialNumber agv)
    {
        if (Stage != TransportStage.Waiting)
        {
            throw new InvalidOperationException($"搬送 {Id} は割り当て待ちでないため、割り当てられません（今の段階：{Stage}）。");
        }

        AssignedAgv = agv;
        if (Request.FromAgv is not null)
        {
            _cargo = CargoPosition.OnAgv; // AGV 自身が搬送元：積み込みを飛ばして、搬送先へ向かう
            return MoveTo(TransportStage.MovingToDestination).Actions;
        }

        return MoveTo(TransportStage.MovingToSource).Actions;
    }

    /// <summary>
    /// 急ぎの搬送のために、AGV を外してよいか（docs/domain/dispatching.md「急ぎの搬送への付け替え」）：搬送元へ移動の段階で、一時停止中でなく、
    /// AGV 自身が搬送元でなく、取りやめを頼まれておらず、まだ一度も外されていない。
    /// </summary>
    public bool CanBeReleased =>
        Stage == TransportStage.MovingToSource && !IsPaused && Request.FromAgv is null && !_cancelRequested && !_released;

    /// <summary>
    /// 急ぎの搬送のために AGV を外し、割り当て待ちに戻す（AGV には何も頼まない。AGV は、急ぎの搬送の割り当てで行き先が変わる）。
    /// </summary>
    /// <exception cref="InvalidOperationException">外してよい状態でないとき。</exception>
    public void Release()
    {
        if (!CanBeReleased)
        {
            throw new InvalidOperationException($"搬送 {Id} は、AGV を外せる状態ではありません（今の段階：{Stage}）。");
        }

        Stage = TransportStage.Waiting;
        AssignedAgv = null;
        _commandDeferred = false;
        _released = true;
    }

    /// <summary>
    /// AGV がパネルに着いた（交通整理から）。運転状態の停止で止める先へ動かしたなら、そこに着いたのは段階と合う知らせとして、何もしない。
    /// </summary>
    public TransportEventResult OnArrived(PanelId panel)
    {
        switch (Stage)
        {
            case TransportStage.MovingToSource when panel == Request.Source.Panel:
                _parkedAt = null;
                return MoveTo(TransportStage.LoweringAtSource);
            case TransportStage.MovingToDestination when panel == Request.Destination.Panel:
                _parkedAt = null;
                return MoveTo(TransportStage.LoweringAtDestination);
            case TransportStage.MovingToSource or TransportStage.MovingToDestination when panel == _parkedAt:
                _parkedAt = null;
                return Parked;
            default:
                return Ignored;
        }
    }

    /// <summary>
    /// 運転状態の停止で、AGV を止める先（待機パネルなど）へ動かした。そこに着いた知らせは、段階と合わないとしない。
    /// 移動の段階でなければ、何もしない（キャリアの上げ下げや受け渡しの途中の AGV は、止める先へ動かさない）。
    /// </summary>
    public void ParkAt(PanelId panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        if (TransportStages.Of(Stage).IsMoving)
        {
            _parkedAt = panel;
        }
    }

    /// <summary>キャリアが下がった（交通整理から）。取りやめを頼まれていれば、受け渡しをせずにキャリアを上げる。</summary>
    public TransportEventResult OnCarrierLowered() => Stage switch
    {
        TransportStage.LoweringAtSource => MoveTo(_cancelRequested ? TransportStage.RaisingAtSource : TransportStage.TransferringAtSource),
        TransportStage.LoweringAtDestination => MoveTo(_cancelRequested ? TransportStage.RaisingAtDestination : TransportStage.TransferringAtDestination),
        _ => Ignored,
    };

    /// <summary>
    /// 受け渡しの相手が、受け渡しを終えた（消耗品の管理から）。受け渡しの途中で中断していたら、完了を正として受け渡しは済んだと記録し、
    /// 「受け渡しの途中で中断した」を解く（中断したまま。やり直せて、取りやめても所在不明にしない。docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
    /// </summary>
    public TransportEventResult OnTransferCompleted()
    {
        switch (Stage)
        {
            case TransportStage.TransferringAtSource:
                _cargo = CargoPosition.OnAgv;
                return MoveTo(TransportStage.RaisingAtSource);
            case TransportStage.TransferringAtDestination:
                _cargo = CargoPosition.Delivered;
                return MoveTo(TransportStage.RaisingAtDestination);
            // 許可を頼んで完了を待っていたところで中断した。上げ下げの途中で中断したもの（OnCarrierCommandDiscarded）は、完了を待っていないので段階と合わない
            case TransportStage.Interrupted when _interruption is { Kind: InterruptionKind.DuringTransfer, At: TransportStage.TransferringAtSource or TransportStage.TransferringAtDestination } interruption:
                _cargo = interruption.At == TransportStage.TransferringAtSource ? CargoPosition.OnAgv : CargoPosition.Delivered;
                _interruption = interruption with { Kind = InterruptionKind.Retryable };
                return RecordedWhileInterrupted;
            default:
                return Ignored;
        }
    }

    /// <summary>キャリアが上がった（交通整理から）。取りやめを頼まれていれば、そこで止まって取りやめる（搬送先で降ろしたあとなら完了）。</summary>
    public TransportEventResult OnCarrierRaised() => Stage switch
    {
        TransportStage.RaisingAtSource when _cancelRequested => MoveTo(TransportStage.Canceled, new NotifyCanceled(Id, AssignedAgv!, Loaded)),
        TransportStage.RaisingAtSource => MoveTo(TransportStage.MovingToDestination),
        TransportStage.RaisingAtDestination when _cancelRequested && _cargo != CargoPosition.Delivered => MoveTo(TransportStage.Canceled, new NotifyCanceled(Id, AssignedAgv!, Loaded: true)),
        TransportStage.RaisingAtDestination => MoveTo(TransportStage.Completed, new NotifyCompleted(Id)),
        TransportStage.RaisingForRetry => MoveTo(Loaded ? TransportStage.MovingToDestination : TransportStage.MovingToSource),
        _ => Ignored,
    };

    /// <summary>
    /// 割り当てたあとの搬送の取りやめを頼まれた（AGV へのコマンドの単位で取りやめる）。
    /// 走っていれば AGV を止めてすぐに取りやめる。受け渡しの途中なら、許可の前ならキャリアを上げて、許可のあとなら受け渡しを終えて
    /// キャリアを上げたところで取りやめる。搬送先で許可を出したあとなら、最後まで終えて完了にする。
    /// 運転状態が停止でも、取りやめに要るコマンドは出す（緊急停止中は、アラームクリアのあとに出す）。
    /// </summary>
    public TransportCancelOutcome RequestCancel()
    {
        var agv = AssignedAgv;
        switch (Stage)
        {
            case TransportStage.MovingToSource or TransportStage.MovingToDestination:
                var loaded = Stage == TransportStage.MovingToDestination;
                Stage = TransportStage.Canceled;
                _commandDeferred = false;
                return new(TransportCancelResult.Canceled, [new StopAgv(agv!), new NotifyCanceled(Id, agv!, loaded)]);

            case TransportStage.LoweringAtSource or TransportStage.LoweringAtDestination when _commandDeferred:
                // キャリアを下げるコマンドをまだ出していない：下げずに、そのまま取りやめる
                var loadedHere = Stage == TransportStage.LoweringAtDestination;
                Stage = TransportStage.Canceled;
                _commandDeferred = false;
                return new(TransportCancelResult.Canceled, [new NotifyCanceled(Id, agv!, loadedHere)]);

            case TransportStage.LoweringAtSource or TransportStage.LoweringAtDestination:
                _cancelRequested = true;
                return new(TransportCancelResult.Canceling, []);

            case TransportStage.TransferringAtSource or TransportStage.TransferringAtDestination when _commandDeferred:
                // 受け渡しの許可をまだ頼んでいない（許可の前）：受け渡しをせずに、キャリアを上げる
                _cancelRequested = true;
                _commandDeferred = false;
                return new(TransportCancelResult.Canceling, MoveTo(Stage == TransportStage.TransferringAtSource ? TransportStage.RaisingAtSource : TransportStage.RaisingAtDestination).Actions);

            case TransportStage.TransferringAtSource or TransportStage.RaisingAtSource:
                _cancelRequested = true;
                return new(TransportCancelResult.Canceling, ReleaseDeferredForCancel());

            case TransportStage.TransferringAtDestination or TransportStage.RaisingAtDestination:
                _cancelRequested = true;
                return new(TransportCancelResult.Completing, ReleaseDeferredForCancel());

            default:
                return new(TransportCancelResult.NotCancelable, []);
        }
    }

    /// <summary>運転状態の停止で出さずにおいたコマンドがあれば、取りやめのために今出す（緊急停止中は出さない）。</summary>
    private IReadOnlyList<TransportAction> ReleaseDeferredForCancel()
    {
        if (!_commandDeferred || _pauses.Contains(PauseReason.AgvStopped) || CommandFor(Stage) is not { } command)
        {
            return [];
        }

        _commandDeferred = false;
        return [command];
    }

    /// <summary>
    /// 一時停止する（AGV が緊急停止中になった、運転状態が停止になった）。一時停止中は、状態は進めるが、次のコマンドは出さない。
    /// </summary>
    public void Pause(PauseReason reason) => _pauses.Add(reason);

    /// <summary>
    /// 一時停止の理由を外す（アラームクリアが完了した、運転状態がスタートになった）。
    /// ほかの理由が残っていなければ、一時停止中に出さなかったコマンドを出す。
    /// </summary>
    public IReadOnlyList<TransportAction> RemovePause(PauseReason reason)
    {
        _pauses.Remove(reason);
        if (_pauses.Count == 0)
        {
            _parkedAt = null; // 動き出すので、止める先には向かわない
        }

        if (_pauses.Count > 0 || !_commandDeferred)
        {
            return [];
        }

        _commandDeferred = false;
        return CommandFor(Stage) is { } command ? [command] : [];
    }

    /// <summary>一時停止中か（理由が1つでも残っている）。</summary>
    public bool IsPaused => _pauses.Count > 0;

    /// <summary>その理由で一時停止しているか。</summary>
    public bool IsPausedBy(PauseReason reason) => _pauses.Contains(reason);

    /// <summary>
    /// 移動の段階なら、その移動（運転状態を停止にして待機パネルへ動かしたあと、もう一度向かわせるのに使う）。移動の段階でなければ null。
    /// </summary>
    public MoveAgv? CurrentMove() =>
        TransportStages.Of(Stage).IsMoving ? (MoveAgv)CommandFor(Stage)! : null;

    /// <summary>
    /// AGV が異常になった。搬送を中断して知らせる。すでに中断していれば、何もしない（中断したときの段階と、受け渡しの途中で中断した覚えを残す）。
    /// 受け渡しの許可を頼んだあとか、キャリアの上げ下げのコマンドを出したあとなら、積んだか降ろしたかわからないので
    /// 「受け渡しの途中で中断した」にする（やり直せない。docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
    /// </summary>
    public IReadOnlyList<TransportAction> Interrupt()
    {
        if (Stage == TransportStage.Interrupted)
        {
            return [];
        }

        var duringTransfer = !_commandDeferred && (TransportStages.Of(Stage).IsTransferring || IsCarrierStage(Stage));
        return InterruptAt(duringTransfer);
    }

    /// <summary>
    /// 位置リセットで、交通整理が渡したキャリアの上げ下げを捨てた（緊急停止したかどうかによらず、位置リセットの完了で呼ぶ）。
    /// 上げ下げの段階で、そのコマンドを出していたら、積んだか降ろしたかわからないので「受け渡しの途中で中断した」にして知らせる
    /// （やり直せない。人が現物を確かめて取りやめる。docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
    /// 上げ下げの段階でないか、コマンドを出さずにおいたなら、何もしない（一時停止を外せば、出さずにおいたコマンドを出す）。
    /// </summary>
    public IReadOnlyList<TransportAction> OnCarrierCommandDiscarded() =>
        _commandDeferred || !IsCarrierStage(Stage) ? [] : InterruptAt(duringTransfer: true);

    /// <summary>キャリアの上げ下げの段階か（やり直しのための上げと、搬送元でまだ何も積んでいない下げも含めて5つ）。</summary>
    private static bool IsCarrierStage(TransportStage stage) => TransportStages.Of(stage).IsCarrier;

    private IReadOnlyList<TransportAction> InterruptAt(bool duringTransfer)
    {
        _interruption = new Interruption(Stage, duringTransfer ? InterruptionKind.DuringTransfer : InterruptionKind.Retryable);
        Stage = TransportStage.Interrupted;
        return [new NotifyInterrupted(Id)];
    }

    /// <summary>
    /// 中断した搬送をやり直す。積んだかどうかで、搬送元か搬送先へ向かうところから進める。キャリアが下がっていれば、先に上げる。
    /// 搬送先で降ろし終えていたら、完了にする。受け渡しの途中で中断していたら、やり直せない。
    /// </summary>
    /// <param name="carrierRaised">AGV のキャリアが上がっているか。</param>
    public InterruptedTransportOutcome Retry(bool carrierRaised)
    {
        if (Stage != TransportStage.Interrupted)
        {
            return new(InterruptedTransportResult.NotInterrupted, []);
        }

        if (InterruptedDuringTransfer)
        {
            return new(InterruptedTransportResult.CannotRetryDuringTransfer, []);
        }

        _interruption = null;
        _commandDeferred = false;
        _cancelRequested = false;
        if (_cargo == CargoPosition.Delivered)
        {
            return carrierRaised
                ? new(InterruptedTransportResult.Completed, MoveTo(TransportStage.Completed, new NotifyCompleted(Id)).Actions)
                : new(InterruptedTransportResult.Resumed, MoveTo(TransportStage.RaisingAtDestination).Actions); // 上がったら完了
        }

        var next = !carrierRaised ? TransportStage.RaisingForRetry : Loaded ? TransportStage.MovingToDestination : TransportStage.MovingToSource;
        return new(InterruptedTransportResult.Resumed, MoveTo(next).Actions);
    }

    /// <summary>
    /// 中断した搬送を取りやめる。割り当てたあとの取りやめと同じく、積んでいれば「積んだまま止まった」と知らせる。
    /// 受け渡しの途中で中断していたら、その消耗品の所在がわからなくなったと知らせる。搬送先で降ろし終えていたら、完了にする。
    /// </summary>
    public InterruptedTransportOutcome CancelInterrupted()
    {
        if (Stage != TransportStage.Interrupted)
        {
            return new(InterruptedTransportResult.NotInterrupted, []);
        }

        var duringTransfer = _interruption is { Kind: InterruptionKind.DuringTransfer };
        _interruption = null;
        if (_cargo == CargoPosition.Delivered)
        {
            Stage = TransportStage.Completed;
            return new(InterruptedTransportResult.Completed, [new NotifyCompleted(Id)]);
        }

        Stage = TransportStage.Canceled;
        var loaded = Loaded && !duringTransfer;
        return new(InterruptedTransportResult.Canceled, [new NotifyCanceled(Id, AssignedAgv!, loaded, CargoLost: duringTransfer)]);
    }

    /// <summary>
    /// 割り当て前の搬送を取りやめる。
    /// </summary>
    public void Cancel()
    {
        if (Stage != TransportStage.Waiting)
        {
            throw new InvalidOperationException($"搬送 {Id} は割り当て前でないため、取りやめられません（今の段階：{Stage}）。");
        }

        Stage = TransportStage.Canceled;
    }

    /// <summary>
    /// 次の段階に進む。起きた事実の知らせはすぐに出し、次の段階のコマンドは一時停止中なら出さずにおく。
    /// </summary>
    private TransportEventResult MoveTo(TransportStage next, params TransportAction[] facts)
    {
        Stage = next;
        var actions = new List<TransportAction>(facts);

        if (CommandFor(next) is { } command)
        {
            // 取りやめの途中は、運転状態の停止では止めない（緊急停止中だけ待つ）
            if (_cancelRequested ? _pauses.Contains(PauseReason.AgvStopped) : _pauses.Count > 0)
            {
                _commandDeferred = true;
            }
            else
            {
                actions.Add(command);
            }
        }

        return new TransportEventResult(true, actions);
    }

    /// <summary>
    /// その段階で出すコマンド。
    /// </summary>
    private TransportAction? CommandFor(TransportStage stage) => stage switch
    {
        TransportStage.MovingToSource => new MoveAgv(AssignedAgv!, Request.Source.Panel),
        TransportStage.LoweringAtSource or TransportStage.LoweringAtDestination => new LowerCarrier(AssignedAgv!),
        TransportStage.TransferringAtSource => new RequestTransferPermission(Id, Request.Source, TransferSide.Load),
        TransportStage.TransferringAtDestination => new RequestTransferPermission(Id, Request.Destination, TransferSide.Unload),
        TransportStage.RaisingAtSource or TransportStage.RaisingAtDestination or TransportStage.RaisingForRetry => new RaiseCarrier(AssignedAgv!),
        TransportStage.MovingToDestination => new MoveAgv(AssignedAgv!, Request.Destination.Panel),
        _ => null,
    };
}
