namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る様子の1つの種類。読み元を読み（<see cref="Read"/>。呼ぶ側の lock の外）、読んだ中身を当てる（<see cref="IScreenReading.TryApply"/>。呼ぶ側の lock の中）。
/// </summary>
internal interface IScreenTopic
{
    /// <summary>送るときの名前（画面の側も、この名前で受け取る）。</summary>
    string Method { get; }

    /// <summary>今の様子。</summary>
    /// <exception cref="InvalidOperationException">まだ一度も読んだ中身を当てていないとき。</exception>
    ScreenMessage Current { get; }

    /// <summary>読み元を読む。当てるまでは、様子を変えない。</summary>
    IScreenReading Read();
}

/// <summary>読んだ中身。</summary>
internal interface IScreenReading
{
    /// <summary>
    /// 読んだ中身を当てる。初めてなら番号1にし、前と違えば番号を進める。
    /// </summary>
    /// <param name="message">当てたあとの今の様子。</param>
    /// <returns>様子が変わった（送る）か。</returns>
    bool TryApply(out ScreenMessage message);
}

/// <summary>
/// 様子の1つの種類。今の様子と番号を持ち、変わったら番号を進める。当てるのは、呼ぶ側の lock の中でだけ行う。
/// </summary>
/// <param name="method">送るときの名前。</param>
/// <param name="read">読み元。</param>
/// <param name="toPayload">番号と中身から、送る形を作る。</param>
/// <param name="comparer">前の中身と同じかを比べる。</param>
internal sealed class ScreenTopic<TState>(string method, Func<TState> read, Func<long, TState, object> toPayload, IEqualityComparer<TState> comparer) : IScreenTopic
{
    private TState? _state;
    private long _version;
    private ScreenMessage? _current;

    public string Method => method;

    public ScreenMessage Current => _current ?? throw new InvalidOperationException($"様子（{method}）を、まだ読んでいません。");

    public IScreenReading Read() => new Reading(this, read());

    private bool TryAdvance(TState state, out ScreenMessage message)
    {
        if (_current is { } current && comparer.Equals(state, _state!))
        {
            message = current;
            return false;
        }

        _state = state;
        _version++;
        message = new ScreenMessage(method, toPayload(_version, state));
        _current = message;
        return true;
    }

    private sealed class Reading(ScreenTopic<TState> topic, TState state) : IScreenReading
    {
        public bool TryApply(out ScreenMessage message) => topic.TryAdvance(state, out message);
    }
}
