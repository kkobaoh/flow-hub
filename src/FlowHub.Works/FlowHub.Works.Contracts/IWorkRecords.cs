namespace FlowHub.Works.Contracts;

/// <summary>ワークの記録を読む口（記録、使っていない「受け入れできる」の知らせ、予約、外したワーク）。記録は変えない。</summary>
public interface IWorkRecords
{
    /// <summary>ワークの記録（ID の順）。</summary>
    IReadOnlyList<WorkRecord> Works();

    /// <summary>まだ使っていない「受け入れできる」の知らせ。</summary>
    IReadOnlyList<AcceptanceSignal> Acceptances();

    /// <summary>予約した知らせ（DB に残さない。再起動したら、知らせはまだ使っていないに戻る）。</summary>
    IReadOnlyList<WorkReservation> Reservations();

    /// <summary>
    /// 記録から外したワーク（取り出された、人が取り除いた）の、外したときの ID（変わらない内部の番号ごと）。新しいほうから決めた件数まで、メモリーにだけ持つ
    /// （搬送の途中で外したワークを、搬送の一覧に外したときの ID で出すため。再起動の前の搬送は残らないので、再起動したら忘れる）。
    /// </summary>
    IReadOnlyDictionary<WorkNumber, WorkId> RemovedWorks();
}
