import { say } from '../../shared/i18n/language';
import { placeText, waitingReasonText, type WaitingRequest } from '../work/api/workWatch';
import { plainAction } from './actionButtons';

const heldHead = 'border-b border-line px-3 py-2.5 text-left font-bold text-ink-muted max-sm:px-1.5';

/**
 * 上位の頼み（待っている）：上位システムから受けた搬送の頼みのうち、装置の様子を見て、まだ配車へ頼んでいないもの。
 * 搬送の番号がまだないので、ふつうの搬送の表とは分け、点線の枠と「上位の頼み」の札で見分けられるようにする。
 * 行の「取りやめ」で、コマンド ID で取りやめる（確かめる画面は、呼び出した側が出す。パーミッションは、搬送の取りやめと同じ）。
 */
export function HostWaitingList({
  waiting,
  blocked,
  showBlocked,
  sending,
  onCancel,
}: {
  readonly waiting: readonly WaitingRequest[];
  /** 「取りやめ」を押せない理由（押せるなら null）。 */
  readonly blocked: string | null;
  /** 押せない理由を、行に出すか（権限がないことは、一覧の上に1つだけ出すので、行には出さない）。 */
  readonly showBlocked: boolean;
  /** 送って、結果を待っている。 */
  readonly sending: boolean;
  readonly onCancel: (commandId: string) => void;
}) {
  return (
    <section data-host-waiting="" aria-labelledby="host-waiting-title" className="flex flex-col gap-2.5 rounded-[10px] border-2 border-dashed border-control-border bg-paper p-4">
      <div className="flex flex-wrap items-center gap-2">
        <h2 id="host-waiting-title" className="m-0 text-base font-bold">
          {say({ ja: '上位の頼み（待っている）', en: 'Host requests (waiting)' })}
        </h2>
        <span className="inline-flex h-6 min-w-6 items-center justify-center rounded-full bg-track px-1.5 font-number text-[15px] font-bold text-graphite">{waiting.length}</span>
      </div>
      <p className="m-0 text-[13px] text-ink-muted">
        {say({ ja: '上位システムから受けた搬送の頼みのうち、装置の様子を見て、まだ運び始めていないものです（AGV の割り当ての前なので、搬送の番号はありません）。待っているわけがなくなると、待ち行列に入ります。取りやめるときは、行の「取りやめ」を使います（取りやめたことは、上位システムへ報告します）。待たせる期限（既定 30分）を過ぎても装置の知らせが来なければ、知らせを待たずに運び始めます。', en: 'Transport requests from the host system that have not started because of the device state. (They have no transport number because no AGV is assigned yet.) They join the queue when the reason for waiting is gone. To cancel one, use "Cancel" on its row (the cancellation is reported to the host system). If the device does not report within the hold time limit (30 minutes by default), the transport starts without waiting.' })}
      </p>
      {/* 列が少ないので、狭い幅でも横へ送らず、折り返して、待っているわけまで見えるようにする */}
      <div className="overflow-x-auto">
        <table className="w-full border-collapse text-sm max-sm:text-[13px]">
          <thead>
            <tr>
              {[say({ ja: 'コマンド ID', en: 'Command ID' }), say({ ja: 'ワーク', en: 'Workpiece' }), say({ ja: '搬送元から搬送先', en: 'From / to' }), say({ ja: '待っているわけ', en: 'Reason for waiting' })].map((name) => (
                <th key={name} scope="col" className={heldHead}>
                  {name}
                </th>
              ))}
              <th scope="col" className={heldHead}>
                <span className="sr-only">{say({ ja: '操作', en: 'Actions' })}</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {waiting.map((w) => (
              <tr key={w.commandId} className="border-b border-disabled-border last:border-b-0">
                <td className="px-3 py-3 align-top font-number font-bold max-sm:px-1.5">{w.commandId}</td>
                <td className="px-3 py-3 align-top font-number font-semibold max-sm:px-1.5">{w.workId}</td>
                <td className="px-3 py-3 align-top font-bold max-sm:px-1.5">
                  {say({ ja: `${placeText(w.source)} から ${placeText(w.destination)}`, en: `${placeText(w.source)} to ${placeText(w.destination)}` })}
                </td>
                <td data-waiting-reason={w.reason} className="px-3 py-3 align-top font-bold text-attention max-sm:px-1.5">
                  {waitingReasonText(w.reason)}
                </td>
                <td className="px-3 py-2 align-top max-sm:px-1.5">
                  <div className="flex justify-end">
                    <button
                      type="button"
                      disabled={blocked !== null || sending}
                      onClick={() => onCancel(w.commandId)}
                      className={plainAction}
                    >
                      {say({ ja: '取りやめ', en: 'Cancel' })}
                    </button>
                  </div>
                  {showBlocked && blocked !== null && <p className="m-0 mt-1.5 ml-auto max-w-60 text-right text-[13px] text-ink-muted">{blocked}</p>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
