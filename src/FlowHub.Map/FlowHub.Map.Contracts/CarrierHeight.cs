namespace FlowHub.Map.Contracts;

/// <summary>キャリアの高さの出どころ。</summary>
public enum CarrierHeightSource
{
    /// <summary>AGV が測った。</summary>
    Measured,

    /// <summary>人が画面から入れた。</summary>
    Manual,
}

/// <summary>受け渡しパネルのキャリアを下げる高さが、設定されているか。</summary>
public abstract record CarrierHeightState
{
    /// <summary>設定されていない（下げるときに AGV が測る）。</summary>
    public static CarrierHeightState None { get; } = new NoCarrierHeight();
}

/// <summary>設定されていない（下げるときに AGV が測る）。</summary>
public sealed record NoCarrierHeight : CarrierHeightState;

/// <summary>受け渡しパネルのキャリアを下げる高さの設定。</summary>
/// <param name="HeightMm">高さ（mm。1 以上）。</param>
/// <param name="SetAt">設定した日時。</param>
public sealed record CarrierHeightSetting(int HeightMm, CarrierHeightSource Source, DateTimeOffset SetAt) : CarrierHeightState;

/// <summary>キャリアの高さを設定した結果（人が画面から入れたときも、AGV が測ったときも）。</summary>
public enum CarrierHeightSaveResult
{
    /// <summary>保存した（空にしたときも、これを返す）。</summary>
    Saved,

    /// <summary>AGV が測った高さより新しい設定か、人が空にした時刻のほうが新しいので、使わなかった（遅れて届いた測定。保存していない）。</summary>
    Superseded,

    /// <summary>公開中の版の受け渡しパネルではない（保存していない）。</summary>
    NotTransferPanel,

    /// <summary>まだマップを公開していない（保存していない）。</summary>
    NoMap,
}
