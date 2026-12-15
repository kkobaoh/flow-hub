namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV ごとの走行（位置、パネルの予約、渡した区間）の保存場所。サーバーを再起動しても、走っている途中の AGV の通り道を予約したまま戻すために使う
/// （docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。中身の文字列の形は、交通整理が決める（保存場所は、そのまま残すだけ）。
/// </summary>
public interface IAgvTravelStore
{
    /// <summary>残しておいた走行（AGV ごと）。残していない AGV は入らない。</summary>
    IReadOnlyDictionary<AgvSerialNumber, string> LoadTravels();

    /// <summary>変わった AGV の走行を、まとめて残す（全部残すか、何も残さない）。</summary>
    void SaveTravels(IReadOnlyDictionary<AgvSerialNumber, string> travels);
}
