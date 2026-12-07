namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV ごとの、コントロールステータスの保存場所。システムを再起動しても、ステータスを残すために使う。
/// </summary>
public interface IControlStatusStore
{
    /// <summary>保存しているコントロールステータス。</summary>
    ControlStatus StatusOf(AgvSerialNumber id);

    /// <summary>コントロールステータスを保存する。</summary>
    void Save(AgvSerialNumber id, ControlStatus status);
}
