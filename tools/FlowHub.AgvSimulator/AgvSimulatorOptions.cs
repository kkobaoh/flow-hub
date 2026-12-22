namespace FlowHub.AgvSimulator;

/// <summary>
/// AGV のシミュレーターの設定。既定値は仮の値で、現場の目安がわかったら合わせる（tools/FlowHub.AgvSimulator/README.md「使い方」）。
/// </summary>
internal sealed record AgvSimulatorOptions
{
    /// <summary>つなぐシステムの URL。</summary>
    public Uri Server { get; init; } = new("http://localhost:5020");

    /// <summary>動かす AGV の ID。</summary>
    public IReadOnlyList<string> Agvs { get; init; } = ["AG0001"];

    /// <summary>走る速さ（mm/秒）。前進・後退にかかる時間は、距離をこれで割る。</summary>
    public double SpeedMmPerSecond { get; init; } = 500;

    /// <summary>90度の回転にかかる秒数（回る角度に比例する）。</summary>
    public double RotateSecondsPer90Degrees { get; init; } = 2;

    /// <summary>キャリアを上げる、下げるのにかかる秒数。</summary>
    public double CarrierSeconds { get; init; } = 3;

    /// <summary>高さのないキャリアを下げるコマンドで、測ったことにする高さ（mm）。</summary>
    public int MeasuredHeightMm { get; init; } = 100;

    /// <summary>起動したときの充電残量（%）。</summary>
    public int InitialBatteryPercent { get; init; } = 100;

    /// <summary>充電残量が 1% 減るまでに走る距離（mm）。</summary>
    public int DrainMmPerPercent { get; init; } = 10_000;

    /// <summary>充電ピンのあるパネルに停車している間、充電残量が 1% 増えるまでの秒数。</summary>
    public double ChargeSecondsPerPercent { get; init; } = 10;

    /// <summary>充電ピンのあるパネルの ID（シミュレーターはマップを知らないので、設定で渡す）。</summary>
    public IReadOnlyList<string> ChargePanels { get; init; } = [];

    /// <summary>値が正しいかを確かめる。</summary>
    /// <exception cref="ArgumentException">値が範囲の外のとき。</exception>
    public void Validate()
    {
        Positive(SpeedMmPerSecond, nameof(SpeedMmPerSecond));
        Positive(RotateSecondsPer90Degrees, nameof(RotateSecondsPer90Degrees));
        Positive(CarrierSeconds, nameof(CarrierSeconds));
        Positive(MeasuredHeightMm, nameof(MeasuredHeightMm));
        Positive(DrainMmPerPercent, nameof(DrainMmPerPercent));
        Positive(ChargeSecondsPerPercent, nameof(ChargeSecondsPerPercent));
        if (InitialBatteryPercent is < 0 or > 100)
        {
            throw new ArgumentException($"{nameof(InitialBatteryPercent)} は 0〜100 にします（{InitialBatteryPercent}）。");
        }

        if (Agvs.Count == 0 || Agvs.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"{nameof(Agvs)} に、動かす AGV の ID を1つ以上入れます。");
        }

        if (!Server.IsAbsoluteUri)
        {
            throw new ArgumentException($"{nameof(Server)} は絶対 URL にします（{Server}）。");
        }
    }

    private static void Positive(double value, string name)
    {
        if (!(value > 0))
        {
            throw new ArgumentException($"{name} は正の値にします（{value}）。");
        }
    }
}
