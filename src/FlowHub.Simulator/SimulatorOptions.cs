namespace FlowHub.Simulator;

/// <summary>
/// 装置・ステーション・上位システムのシミュレーターの設定（appsettings の「Simulator」）。待ち時間の既定値は仮の値。
/// </summary>
public sealed record SimulatorOptions
{
    /// <summary>装置に受け渡しの許可を出してから、完了を通知するまでの待ち時間（既定は10秒）。</summary>
    public TimeSpan DeviceTransferDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>ステーションに受け渡しの許可を出してから、完了を通知するまでの待ち時間（既定は10秒）。</summary>
    public TimeSpan StationTransferDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>ステーションに出庫を頼んでから、「出た」を通知するまでの待ち時間（既定は10秒）。</summary>
    public TimeSpan ShipmentDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>使い終えた消耗品がステーションに戻ってから、廃棄品として排出するまでの時間（既定は10分）。</summary>
    public TimeSpan DiscardDelay { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>上位システムに補充を頼んでから、入庫するまでの待ち時間（既定は60秒）。</summary>
    public TimeSpan ReplenishmentDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>補充を入庫するステーションの ID。指定がなければ、ID の順で一番目のステーション。</summary>
    public string? ReplenishmentStation { get; init; }

    /// <summary>
    /// 補充を入れるステーションを、頼みごとに、その品種を扱うステーションの中で順に替えるか（既定は替えない）。ステーションが多い現場の見本で、1台に集まらないようにする。
    /// <see cref="ReplenishmentStation"/> を書いていれば、そちらを使う。
    /// </summary>
    public bool SpreadReplenishment { get; init; }

    /// <summary>ステーションにプレートを頼んでから、作れるかを応えるまでの待ち時間（既定は5秒）。</summary>
    public TimeSpan PlateAnswerDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>作れると応えてから、プレートができたと知らせるまでの待ち時間（既定は30秒）。</summary>
    public TimeSpan PlateMakeDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>装置にプレートを降ろしてから、使い終わってプレートごとの回収を指示するまでの時間（既定は5分）。</summary>
    public TimeSpan PlateUseDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>装置にワークの加工をリクエストしてから、「加工が終わった」を知らせるまでの待ち時間（既定は60秒）。</summary>
    public TimeSpan WorkProcessingDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>ローダーにワークを出庫してから、人が「取り出した」と知らせるまでの待ち時間（既定は30秒）。</summary>
    public TimeSpan WorkTakeOutDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// ローダーにワークを入庫する間隔（間隔ごとに、設定のあるローダーへ、置ける数に空きがあれば1個ずつ「入庫した」を知らせる）。0 以下なら入庫しない（既定）。
    /// </summary>
    public TimeSpan WorkEntryInterval { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// 上位システムの代わりに、仮の上位（<see cref="HostSimulator"/>）を使うか（既定は使わない）。使うと、上位への報告を、上位の URL へ送らずに、プロセスの中で受ける
    /// （上位と連携するモードを選んだのに、これも上位の URL もなければ、起動を止める）。
    /// </summary>
    public bool UseHost { get; init; }
}
