import { say, sayEach } from '../shared/i18n/language';
import { emptyBox } from '../shared/components/forms';
import { Notice } from '../shared/components/Notice';
import { useState } from 'react';
import { dateTimeOf } from '../shared/utils/dateTime';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import type { Permissions } from '../features/auth/permissions';
import {
  cancelBlockedReason,
  heldCancelBlockedReason,
  hostRequestedSuspension,
  initialTransportTab,
  permissionNote,
  retryBlockedReason,
  transportsOf,
  type Transport,
  type TransportStage,
} from '../features/dispatch/transports';
import type { WaitingRequest } from '../features/work/api/workWatch';
import { darkAction, plainAction } from '../features/dispatch/actionButtons';
import { HostWaitingList } from '../features/dispatch/HostWaitingList';
import { Tabs } from '../shared/components/Tabs';
import { useCommand } from '../shared/utils/useCommand';
import { useOpenTarget } from '../shared/utils/useOpenTarget';

export interface DispatchPageProps {
  readonly transports: readonly Transport[];
  /**
   * 上位の頼みのうち、装置の様子を見て待たせているもの（ワークのコネクテッド。docs/domain/host-link.md「コネクテッドの中身」）。
   * まだ配車へ頼んでいないので、搬送の番号がない。待ち行列のタブに、ふつうの搬送と分けて並べる。なければ、何も足さない。
   */
  readonly waiting?: readonly WaitingRequest[];
  readonly permissions: Permissions;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
  /** 搬送を取りやめる（確かめる画面で選んだあと）。結果の知らせがあれば、その文を返す。 */
  readonly onCancel: (number: number) => Promise<string | null>;
  /** 中断した搬送をやり直す（確かめる画面で選んだあと）。結果の知らせがあれば、その文を返す。 */
  readonly onRetry: (number: number) => Promise<string | null>;
  /** 中断した搬送を取りやめる（確かめる画面で選んだあと）。結果の知らせがあれば、その文を返す。 */
  readonly onCancelInterrupted: (number: number) => Promise<string | null>;
  /** 受け渡しの許可を断った搬送の、許可を頼み直す（確かめる画面で選んだあと）。結果の知らせの文を返す。 */
  readonly onRetryPermission: (number: number) => Promise<string | null>;
  /** 待たせている上位の頼みを、コマンド ID で取りやめる（確かめる画面で選んだあと）。結果の知らせの文を返す。 */
  readonly onCancelHeld: (commandId: string) => Promise<string | null>;
}

const TABS: readonly { readonly stage: TransportStage; readonly label: string; readonly note: string; readonly empty: string }[] = sayEach([
  {
    stage: 'queued',
    label: { ja: '待ち行列', en: 'Queue' },
    note: { ja: '必要時刻が早い順に並べています。割り当てられる AGV が空いたら、上から割り当てます。', en: 'Listed in order of required time. When a suitable AGV is free, transports are assigned from the top.' },
    empty: { ja: '待ち行列にある搬送はありません。', en: 'There are no transports in the queue.' },
  },
  {
    stage: 'running',
    label: { ja: '走っている', en: 'Running' },
    note: { ja: '取りやめると、まだ AGV に渡していない指示を取り下げます。AGV は、受け取った指示を終えたところで止まります。', en: 'Canceling withdraws the instructions not yet given to the AGV. The AGV stops after finishing the instructions it has received.' },
    empty: { ja: '走っている搬送はありません。', en: 'There are no running transports.' },
  },
  {
    stage: 'suspended',
    label: { ja: '中断した', en: 'Interrupted' },
    note: { ja: 'AGV が異常になったか、経路が見つからずに止まった搬送です。AGV が動かせるようになったら、やり直すか取りやめるかを選びます（上位システムの頼みの搬送は、取りやめだけです）。', en: 'Transports that stopped because of an AGV fault or because no route was found. When the AGV can move again, choose whether to retry or cancel (host system requests can only be canceled).' },
    empty: { ja: '中断した搬送はありません。', en: 'There are no interrupted transports.' },
  },
]);

const CANCEL_BODY: Record<TransportStage, string> = sayEach({
  queued: { ja: 'まだ AGV を割り当てていない搬送の要求を、取り下げます。', en: 'The transport request, which has no AGV assigned yet, is withdrawn.' },
  running: { ja: 'まだ AGV に渡していない指示を取り下げます。AGV は、受け取った指示を終えたところで止まります。ものを積んでいれば、載せたまま待ちます。', en: 'Instructions not yet given to the AGV are withdrawn. The AGV stops after finishing the instructions it has received. If it has a load on board, it waits with it.' },
  suspended: { ja: '中断した搬送を終わりにします。AGV がものを積んでいれば、載せたまま待ちます。受け渡しの途中で中断していたら、その消耗品を所在不明にします。', en: 'The interrupted transport is ended. If the AGV has a load on board, it waits with it. If the transport was interrupted during a transfer, those consumables are marked as location unknown.' },
});

/** 中断した上位の頼みの搬送の行に出す文（「やり直す」の代わり。docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。 */
const HOST_REQUESTED_NOTE =
  { ja: 'この搬送は、上位システムの頼みです。中断したことは、上位システムへ報告してあります。やり直しはできません。取りやめて、上位システムの次の頼みを待ちます。', en: 'This transport was requested by the host system. The interruption has been reported to it. It cannot be retried. Cancel it and wait for the next host request.' };

type PendingAction = 'cancel' | 'retry' | 'retryPermission';

/** 確かめる画面の文。 */
const CONFIRM: Readonly<Record<PendingAction, { readonly ask: (transport: string) => string; readonly label: string; readonly tone: 'primary' | 'danger'; readonly body: (transport: Transport) => string }>> = sayEach({
  cancel: { ask: (t: string) => say({ ja: `${t} を取りやめますか？`, en: `Cancel ${t}?` }), label: { ja: '取りやめる', en: 'Cancel transport' }, tone: 'danger', body: (t: Transport) => CANCEL_BODY[t.status.stage] },
  retry: {
    ask: (t: string) => say({ ja: `${t} をやり直しますか？`, en: `Retry ${t}?` }),
    label: { ja: 'やり直す', en: 'Retry' },
    tone: 'primary',
    body: () => say({ ja: '積んでいなければ搬送元へ、積んでいれば搬送先へ向かうところからやり直します。キャリアが下がっていれば、先に上げます。', en: 'The transport restarts from heading to the source if nothing is loaded, or to the destination if loaded. If the carrier is lowered, it is raised first.' }),
  },
  retryPermission: {
    ask: (t: string) => say({ ja: `${t} の受け渡しの許可を頼み直しますか？`, en: `Request transfer permission again for ${t}?` }),
    label: { ja: '許可を頼み直す', en: 'Request permission again' },
    tone: 'primary',
    body: () => say({ ja: 'ストッカーを直したあとに押します。消耗品の管理が、許可を出せるかを判断し直します。許可できれば、装置へ許可を出して受け渡しを進めます。', en: 'Use this after correcting the stocker. Consumable management checks again whether the transfer can be permitted. If so, the device is given permission and the transfer proceeds.' }),
  },
});

/** 確かめる画面で、今の様子では実行を押せない理由（押せるなら null）。一覧のボタンと同じ決まりで、今の搬送から引き直す。 */
function pendingBlockedReason(transport: Transport, action: PendingAction, permissions: Permissions, offline: boolean): string | null {
  switch (action) {
    case 'cancel':
      return cancelBlockedReason(transport, permissions, offline);
    case 'retry':
      return transport.status.stage === 'suspended' ? retryBlockedReason(transport, permissions, offline) : say({ ja: '中断した搬送ではなくなったので、やり直せません。', en: 'The transport is no longer interrupted, so it cannot be retried.' });
    case 'retryPermission':
      return cancelBlockedReason(transport, permissions, offline) ?? transport.refusalBlocked ?? (transport.refusal == null ? say({ ja: '受け渡しの許可を断った搬送ではなくなりました。', en: 'The transport is no longer waiting after a refused transfer.' }) : null);
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(action satisfies never)}`);
  }
}

const cell = 'px-3 py-3.5 align-top';

/** 搬送の一覧（docs/screens.md の「2 搬送の一覧」）。待ち行列、走っている搬送、中断した搬送をタブで分けて見る。 */
export function DispatchPage({ transports, waiting = [], permissions, offline, onCancel, onRetry, onCancelInterrupted, onRetryPermission, onCancelHeld }: DispatchPageProps) {
  const [stage, setStage] = useState<TransportStage>(() => initialTransportTab(transports));
  // 確かめる画面を出している操作（取りやめるか、中断した搬送のやり直しか）。搬送は番号だけ持ち、描くたびと送るときに今の様子から引き直す
  const [pending, setPending] = useOpenTarget(
    (p: { readonly number: number; readonly action: PendingAction }) => transports.find((t) => t.number === p.number),
    (p) => setNotice(say({ ja: `搬送 #${p.number} は、もう一覧にありません（終わったか、ほかの画面で取りやめられたかもしれません）。送りませんでした。`, en: `Transport #${p.number} is no longer in the list (it may have finished or been canceled on another screen). Nothing was sent.` })),
  );
  // 確かめる画面を出している、待たせている上位の頼みの取りやめ（コマンド ID）
  const [pendingHeld, setPendingHeld] = useOpenTarget(
    (commandId: string) => waiting.find((w) => w.commandId === commandId),
    (commandId) => setNotice(say({ ja: `上位の頼み ${commandId} は、もう待っていません（運び始めたか、終わったか、ほかの画面で取りやめられたかもしれません）。送りませんでした。`, en: `Host request ${commandId} is no longer waiting (it may have started, finished, or been canceled on another screen). Nothing was sent.` })),
  );
  // 送って結果を待っているあいだは、取りやめを押せなくする。結果の知らせは、一覧の上に出す（次に送ったら消す）
  const { sending, notice, setNotice, send } = useCommand();
  const current = TABS.find((t) => t.stage === stage) ?? TABS[1]!;
  const rows = transportsOf(transports, stage);
  const noPermission = permissionNote(permissions);
  const blocked = pending === null ? null : pendingBlockedReason(pending.target, pending.key.action, permissions, offline);
  const confirming = pending === null ? null : CONFIRM[pending.key.action];
  const heldBlocked = heldCancelBlockedReason(permissions, offline);

  const confirm = (action: PendingAction, transport: Transport) => {
    setPending(null);
    const suspended = transport.status.stage === 'suspended';
    const operate = action === 'retry' ? onRetry : action === 'retryPermission' ? onRetryPermission : suspended ? onCancelInterrupted : onCancel;
    void send(() => operate(transport.number));
  };

  return (
    <>
      <Tabs
        label={say({ ja: '搬送の段階', en: 'Transport steps' })}
        tabs={TABS.map((t) => {
          // 待たせている上位の頼みは、待ち行列のタブに出すので、その件数に数える
          const count = transportsOf(transports, t.stage).length + (t.stage === 'queued' ? waiting.length : 0);
          return [t.stage, <TabName key={t.stage} label={t.label} count={count} alert={t.stage === 'suspended' && count > 0} />] as const;
        })}
        current={stage}
        onSelect={setStage}
      />
      <p className="m-0 text-sm text-ink-muted">{current.note}</p>
      {noPermission !== null && <p className="m-0 text-sm font-bold text-graphite">{noPermission}</p>}
      <Notice text={notice} role="status" />

      {stage === 'queued' && waiting.length > 0 && (
        <HostWaitingList waiting={waiting} blocked={heldBlocked} showBlocked={noPermission === null} sending={sending} onCancel={setPendingHeld} />
      )}

      {rows.length === 0 ? (
        <p className={emptyBox}>{current.empty}</p>
      ) : (
        <div className="relative overflow-x-auto rounded-[10px] border border-line bg-paper">
          <table className="w-full min-w-[860px] border-collapse text-sm">
            <thead>
              <tr className="text-left text-ink-muted">
                {[say({ ja: '搬送', en: 'Transport' }), say({ ja: '種類', en: 'Type' }), say({ ja: '搬送元から搬送先', en: 'From / to' }), say({ ja: '必要時刻', en: 'Required time' }), 'AGV', say({ ja: 'いまの段階', en: 'Current step' })].map((name, i) => (
                  <th key={name} scope="col" className={`border-b border-line py-2.5 font-bold ${i === 0 ? 'px-4' : 'px-3'}`}>
                    {name}
                  </th>
                ))}
                <th scope="col" className="border-b border-line px-4 py-2.5">
                  <span className="sr-only">{say({ ja: '操作', en: 'Actions' })}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {rows.map((t) => {
                const suspended = t.status.stage === 'suspended';
                const cancelBlocked = cancelBlockedReason(t, permissions, offline);
                // 中断した上位の頼みの搬送は、「やり直す」を出さず、取りやめだけにする（上位の次の頼みを待つ）
                const hostOwned = hostRequestedSuspension(t);
                const retryBlocked = suspended && !hostOwned ? retryBlockedReason(t, permissions, offline) : null;
                // 権限がないことは、一覧の上に1つだけ出す。中断した搬送は、やり直せない理由を優先して出す
                const reason = noPermission === null ? (retryBlocked ?? t.refusalBlocked ?? cancelBlocked) : null;
                return (
                  <tr key={t.number} className="border-b border-disabled-border last:border-b-0">
                    <td className="px-4 py-3.5 align-top font-number text-lg font-bold">#{t.number}</td>
                    <td className={cell}>
                      {t.kind}
                      {t.method !== null && (
                        <span data-method="" className="ml-2 inline-block rounded-full bg-track px-2 py-0.5 text-xs font-bold whitespace-nowrap text-graphite">
                          {t.method}
                        </span>
                      )}
                    </td>
                    <td className={cell}>
                      <div className="font-bold">
                        {say({ ja: `${t.from} から ${t.to}`, en: `${t.from} to ${t.to}` })}
                      </div>
                      <div className="text-[13px] text-ink-muted">{t.cargo}</div>
                    </td>
                    <td className={`${cell} font-number text-base font-semibold`}>{dateTimeOf(t.neededBy)}</td>
                    <td className={cell}>{t.agv ?? '－'}</td>
                    <td className={cell}>
                      <div className="font-bold">{t.step}</div>
                      {t.stepNote !== '' && <div className="text-[13px] text-ink-muted">{t.stepNote}</div>}
                      {t.refusal != null && (
                        <div data-refusal="" className="mt-1 text-[13px] font-bold text-attention">
                          {t.refusal}
                        </div>
                      )}
                      {hostOwned && (
                        <div data-left-to-host="" className="mt-1 max-w-80 text-[13px] text-ink-muted">
                          {say(HOST_REQUESTED_NOTE)}
                        </div>
                      )}
                    </td>
                    <td className="px-4 py-2.5 align-top">
                      <div className="flex justify-end gap-2">
                        {t.refusal != null && (
                          <button
                            type="button"
                            disabled={cancelBlocked !== null || t.refusalBlocked != null || sending}
                            onClick={() => setPending({ number: t.number, action: 'retryPermission' })}
                            className={darkAction}
                          >
                            {say({ ja: '許可を頼み直す', en: 'Request permission again' })}
                          </button>
                        )}
                        {suspended && !hostOwned && (
                          <button
                            type="button"
                            disabled={retryBlocked !== null || sending}
                            onClick={() => setPending({ number: t.number, action: 'retry' })}
                            className={darkAction}
                          >
                            {say({ ja: 'やり直す', en: 'Retry' })}
                          </button>
                        )}
                        <button
                          type="button"
                          disabled={cancelBlocked !== null || sending}
                          onClick={() => setPending({ number: t.number, action: 'cancel' })}
                          className={plainAction}
                        >
                          {say({ ja: '取りやめる', en: 'Cancel' })}
                        </button>
                      </div>
                      {reason !== null && <p className="m-0 mt-1.5 ml-auto max-w-60 text-right text-[13px] text-ink-muted">{reason}</p>}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}

      {pendingHeld !== null && (
        <ConfirmDialog
          title={say({ ja: '上位の頼みを取りやめますか', en: 'Cancel the host request?' })}
          body={say({ ja: `上位システムの頼み ${pendingHeld.target.commandId}（ワーク ${pendingHeld.target.workId}）は、まだ運び始めていません。取りやめると、ワークは搬送元に置いたままになり、上位システムへ「取りやめた」と報告します。`, en: `Host request ${pendingHeld.target.commandId} (workpiece ${pendingHeld.target.workId}) has not started yet. If you cancel it, the workpiece stays at the source and the cancellation is reported to the host system.` })}
          confirmLabel={say({ ja: '取りやめる', en: 'Cancel request' })}
          tone="danger"
          blocked={heldBlocked}
          onConfirm={() => {
            setPendingHeld(null);
            void send(() => onCancelHeld(pendingHeld.key));
          }}
          onCancel={() => setPendingHeld(null)}
        />
      )}

      {pending !== null && confirming !== null && (
        <ConfirmDialog
          title={confirming.ask(say({ ja: `搬送 #${pending.target.number}`, en: `transport #${pending.target.number}` }))}
          body={confirming.body(pending.target)}
          confirmLabel={confirming.label}
          tone={confirming.tone}
          blocked={blocked}
          onConfirm={() => confirm(pending.key.action, pending.target)}
          onCancel={() => setPending(null)}
        />
      )}
    </>
  );
}

/** タブの名前と件数（中断した搬送があれば、目立たせる）。 */
function TabName({ label, count, alert }: { readonly label: string; readonly count: number; readonly alert: boolean }) {
  return (
    <>
      {label}
      <span className={`inline-flex h-6 min-w-6 items-center justify-center rounded-full px-1.5 font-number text-[15px] ${alert ? 'bg-attention text-white' : 'bg-track text-graphite'}`}>{count}</span>
    </>
  );
}
