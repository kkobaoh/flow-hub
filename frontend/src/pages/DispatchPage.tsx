import { useState } from 'react';
import { clockOf } from '../shared/utils/dateTime';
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
import { placeText, waitingReasonText, type WaitingRequest } from '../features/work/api/workWatch';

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

const TABS: readonly { readonly stage: TransportStage; readonly label: string; readonly note: string; readonly empty: string }[] = [
  {
    stage: 'queued',
    label: '待ち行列',
    note: '必要時刻が早い順に並べています。割り当てられる AGV が空いたら、上から割り当てます。',
    empty: '待ち行列にある搬送はありません。',
  },
  {
    stage: 'running',
    label: '走っている',
    note: '取りやめると、まだ AGV に渡していない指示を取り下げます。AGV は、受け取った指示を終えたところで止まります。',
    empty: '走っている搬送はありません。',
  },
  {
    stage: 'suspended',
    label: '中断した',
    note: 'AGV が異常になったか、経路が見つからずに止まった搬送です。AGV が動かせるようになったら、やり直すか取りやめるかを選びます（上位システムの頼みの搬送は、取りやめだけです）。',
    empty: '中断した搬送はありません。',
  },
];

const CANCEL_BODY: Record<TransportStage, string> = {
  queued: 'まだ AGV を割り当てていない搬送の要求を、取り下げます。',
  running: 'まだ AGV に渡していない指示を取り下げます。AGV は、受け取った指示を終えたところで止まります。ものを積んでいれば、載せたまま待ちます。',
  suspended: '中断した搬送を終わりにします。AGV がものを積んでいれば、載せたまま待ちます。受け渡しの途中で中断していたら、その消耗品を所在不明にします。',
};

const RETRY_PERMISSION_BODY =
  'ストッカーを直したあとに押します。消耗品の管理が、許可を出せるかを判断し直します。許可できれば、装置へ許可を出して受け渡しを進めます。';

const RETRY_BODY = '積んでいなければ搬送元へ、積んでいれば搬送先へ向かうところからやり直します。キャリアが下がっていれば、先に上げます。';

/** 中断した上位の頼みの搬送の行に出す文（「やり直す」の代わり。docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。 */
const HOST_REQUESTED_NOTE =
  'この搬送は、上位システムの頼みです。中断したことは、上位システムへ報告してあります。やり直しはできません。取りやめて、上位システムの次の頼みを待ちます。';

type PendingAction ='cancel' | 'retry' | 'retryPermission';

/** 確かめる画面で、今の様子では実行を押せない理由（押せるなら null）。一覧のボタンと同じ決まりで、今の搬送から引き直す。 */
function pendingBlockedReason(transport: Transport, action: PendingAction, permissions: Permissions, offline: boolean): string | null {
  switch (action) {
    case 'cancel':
      return cancelBlockedReason(transport, permissions, offline);
    case 'retry':
      return transport.status.stage === 'suspended' ? retryBlockedReason(transport, permissions, offline) : '中断した搬送ではなくなったので、やり直せません。';
    case 'retryPermission':
      return cancelBlockedReason(transport, permissions, offline) ?? transport.refusalBlocked ?? (transport.refusal == null ? '受け渡しの許可を断った搬送ではなくなりました。' : null);
    default:
      throw new Error(`知らない操作です: ${JSON.stringify(action satisfies never)}`);
  }
}

const actionButton =
  'min-h-11 rounded-lg px-3.5 text-sm font-bold whitespace-nowrap focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed';
const cell = 'px-3 py-3.5 align-top';

const heldHead = 'border-b border-line px-3 py-2.5 text-left font-bold text-ink-muted max-sm:px-1.5';

/**
 * 上位の頼み（待っている）：上位システムから受けた搬送の頼みのうち、装置の様子を見て、まだ配車へ頼んでいないもの。
 * 搬送の番号がまだないので、ふつうの搬送の表とは分け、点線の枠と「上位の頼み」の札で見分けられるようにする。
 * 行の「取りやめ」で、コマンド ID で取りやめる（確かめる画面は、呼び出した側が出す。パーミッションは、搬送の取りやめと同じ）。
 */
function HostWaitingList({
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
          上位の頼み（待っている）
        </h2>
        <span className="inline-flex h-6 min-w-6 items-center justify-center rounded-full bg-track px-1.5 font-number text-[15px] font-bold text-graphite">{waiting.length}</span>
      </div>
      <p className="m-0 text-[13px] text-ink-muted">
        上位システムから受けた搬送の頼みのうち、装置の様子を見て、まだ運び始めていないものです（AGV の割り当ての前なので、搬送の番号はありません）。待っているわけがなくなると、待ち行列に入ります。取りやめるときは、行の「取りやめ」を使います（取りやめたことは、上位システムへ報告します）。待たせる期限（既定 30分）を過ぎても装置の知らせが来なければ、知らせを待たずに運び始めます。
      </p>
      {/* 列が少ないので、狭い幅でも横へ送らず、折り返して、待っているわけまで見えるようにする */}
      <div className="overflow-x-auto">
        <table className="w-full border-collapse text-sm max-sm:text-[13px]">
          <thead>
            <tr>
              <th scope="col" className={heldHead}>
                コマンド ID
              </th>
              <th scope="col" className={heldHead}>
                ワーク
              </th>
              <th scope="col" className={heldHead}>
                搬送元から搬送先
              </th>
              <th scope="col" className={heldHead}>
                待っているわけ
              </th>
              <th scope="col" className={heldHead}>
                <span className="sr-only">操作</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {waiting.map((w) => (
              <tr key={w.commandId} className="border-b border-disabled-border last:border-b-0">
                <td className="px-3 py-3 align-top font-number font-bold max-sm:px-1.5">{w.commandId}</td>
                <td className="px-3 py-3 align-top font-number font-semibold max-sm:px-1.5">{w.workId}</td>
                <td className="px-3 py-3 align-top font-bold max-sm:px-1.5">
                  {placeText(w.source)} から {placeText(w.destination)}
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
                      className={`${actionButton} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`}
                    >
                      取りやめ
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

/** 搬送の一覧（docs/screens.md の「2 搬送の一覧」）。待ち行列、走っている搬送、中断した搬送をタブで分けて見る。 */
export function DispatchPage({ transports, waiting = [], permissions, offline, onCancel, onRetry, onCancelInterrupted, onRetryPermission, onCancelHeld }: DispatchPageProps) {
  const [stage, setStage] = useState<TransportStage>(() => initialTransportTab(transports));
  // 確かめる画面を出している操作（取りやめるか、中断した搬送のやり直しか）。搬送は番号だけ持ち、描くたびと送るときに今の様子から引き直す
  const [pending, setPending] = useState<{ readonly number: number; readonly action: PendingAction } | null>(null);
  // 確かめる画面を出している、待たせている上位の頼みの取りやめ（コマンド ID）
  const [pendingHeld, setPendingHeld] = useState<string | null>(null);
  // 送って結果を待っているあいだは、取りやめを押せなくする。結果の知らせは、一覧の上に出す（次に送ったら消す）
  const [sending, setSending] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const current = TABS.find((t) => t.stage === stage) ?? TABS[1]!;
  const rows = transportsOf(transports, stage);
  const noPermission = permissionNote(permissions);
  const target = pending === null ? null : (transports.find((t) => t.number === pending.number) ?? null);
  if (pending !== null && target === null) {
    // 確かめているあいだに一覧から消えた（終わった、ほかの画面で取りやめた）。送らずに閉じて知らせる
    setPending(null);
    setNotice(`搬送 #${pending.number} は、もう一覧にありません（終わったか、ほかの画面で取りやめられたかもしれません）。送りませんでした。`);
  }
  const blocked = pending === null || target === null ? null : pendingBlockedReason(target, pending.action, permissions, offline);

  // 待たせている上位の頼みの取りやめ。頼みはコマンド ID だけ持ち、描くたびと送るときに今の様子から引き直す
  const heldBlocked = heldCancelBlockedReason(permissions, offline);
  const heldTarget = pendingHeld === null ? null : (waiting.find((w) => w.commandId === pendingHeld) ?? null);
  if (pendingHeld !== null && heldTarget === null) {
    // 確かめているあいだに、待っている一覧から消えた。送らずに閉じて知らせる
    setPendingHeld(null);
    setNotice(`上位の頼み ${pendingHeld} は、もう待っていません（運び始めたか、終わったか、ほかの画面で取りやめられたかもしれません）。送りませんでした。`);
  }
  const confirmHeld = async () => {
    if (heldTarget === null || heldBlocked !== null) {
      return;
    }
    const { commandId } = heldTarget;
    setPendingHeld(null);
    setSending(true);
    setNotice(null);
    try {
      setNotice(await onCancelHeld(commandId));
    } finally {
      setSending(false);
    }
  };

  const confirm = async () => {
    if (pending === null || target === null || blocked !== null) {
      return;
    }
    const { action } = pending;
    const transport = target;
    setPending(null);
    setSending(true);
    setNotice(null);
    try {
      const suspended = transport.status.stage === 'suspended';
      const send = action === 'retry' ? onRetry : action === 'retryPermission' ? onRetryPermission : suspended ? onCancelInterrupted : onCancel;
      setNotice(await send(transport.number));
    } finally {
      setSending(false);
    }
  };

  return (
    <>
      <div role="tablist" aria-label="搬送の段階" className="flex flex-wrap gap-1 border-b-2 border-line">
        {TABS.map((t) => {
          // 待たせている上位の頼みは、待ち行列のタブに出すので、その件数に数える
          const count = transportsOf(transports, t.stage).length + (t.stage === 'queued' ? waiting.length : 0);
          const selected = t.stage === stage;
          const alert = t.stage === 'suspended' && count > 0;
          return (
            <button
              key={t.stage}
              type="button"
              role="tab"
              aria-selected={selected}
              onClick={() => setStage(t.stage)}
              className={`-mb-0.5 flex min-h-12 items-center gap-2 border-b-3 px-4.5 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-focus ${selected ? 'border-graphite text-graphite' : 'border-transparent text-ink-muted'}`}
            >
              {t.label}
              <span
                className={`inline-flex h-6 min-w-6 items-center justify-center rounded-full px-1.5 font-number text-[15px] ${alert ? 'bg-attention text-white' : 'bg-track text-graphite'}`}
              >
                {count}
              </span>
            </button>
          );
        })}
      </div>
      <p className="m-0 text-sm text-ink-muted">{current.note}</p>
      {noPermission !== null && <p className="m-0 text-sm font-bold text-graphite">{noPermission}</p>}
      {notice !== null && (
        <p role="status" className="m-0 text-sm font-bold text-attention">
          {notice}
        </p>
      )}

      {stage === 'queued' && waiting.length > 0 && (
        <HostWaitingList waiting={waiting} blocked={heldBlocked} showBlocked={noPermission === null} sending={sending} onCancel={setPendingHeld} />
      )}

      {rows.length === 0 ? (
        <p className="m-0 rounded-[10px] border border-line bg-paper p-5 text-[15px] text-ink-muted">{current.empty}</p>
      ) : (
        <div className="relative overflow-x-auto rounded-[10px] border border-line bg-paper">
          <table className="w-full min-w-[860px] border-collapse text-sm">
            <thead>
              <tr className="text-left text-ink-muted">
                <th scope="col" className="border-b border-line px-4 py-2.5 font-bold">
                  搬送
                </th>
                <th scope="col" className="border-b border-line px-3 py-2.5 font-bold">
                  種類
                </th>
                <th scope="col" className="border-b border-line px-3 py-2.5 font-bold">
                  搬送元から搬送先
                </th>
                <th scope="col" className="border-b border-line px-3 py-2.5 font-bold">
                  必要時刻
                </th>
                <th scope="col" className="border-b border-line px-3 py-2.5 font-bold">
                  AGV
                </th>
                <th scope="col" className="border-b border-line px-3 py-2.5 font-bold">
                  いまの段階
                </th>
                <th scope="col" className="border-b border-line px-4 py-2.5">
                  <span className="sr-only">操作</span>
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
                        {t.from} から {t.to}
                      </div>
                      <div className="text-[13px] text-ink-muted">{t.cargo}</div>
                    </td>
                    <td className={`${cell} font-number text-base font-semibold`}>{clockOf(t.neededBy)}</td>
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
                          {HOST_REQUESTED_NOTE}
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
                            className={`${actionButton} bg-graphite text-white disabled:bg-disabled-border disabled:text-disabled-text`}
                          >
                            許可を頼み直す
                          </button>
                        )}
                        {suspended && !hostOwned && (
                          <button
                            type="button"
                            disabled={retryBlocked !== null || sending}
                            onClick={() => setPending({ number: t.number, action: 'retry' })}
                            className={`${actionButton} bg-graphite text-white disabled:bg-disabled-border disabled:text-disabled-text`}
                          >
                            やり直す
                          </button>
                        )}
                        <button
                          type="button"
                          disabled={cancelBlocked !== null || sending}
                          onClick={() => setPending({ number: t.number, action: 'cancel' })}
                          className={`${actionButton} border border-control-border bg-white text-graphite disabled:border-disabled-border disabled:bg-ground disabled:text-disabled-text`}
                        >
                          取りやめる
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

      {heldTarget !== null && (
        <ConfirmDialog
          title="上位の頼みを取りやめますか"
          body={`上位システムの頼み ${heldTarget.commandId}（ワーク ${heldTarget.workId}）は、まだ運び始めていません。取りやめると、ワークは搬送元に置いたままになり、上位システムへ「取りやめた」と報告します。`}
          confirmLabel="取りやめる"
          tone="danger"
          blocked={heldBlocked}
          onConfirm={() => void confirmHeld()}
          onCancel={() => setPendingHeld(null)}
        />
      )}

      {pending !== null &&
        target !== null &&
        (pending.action === 'retryPermission' ? (
          <ConfirmDialog
            title={`搬送 #${target.number} の受け渡しの許可を頼み直しますか？`}
            body={RETRY_PERMISSION_BODY}
            confirmLabel="許可を頼み直す"
            tone="primary"
            blocked={blocked}
            onConfirm={() => void confirm()}
            onCancel={() => setPending(null)}
          />
        ) : pending.action === 'retry' ? (
          <ConfirmDialog
            title={`搬送 #${target.number} をやり直しますか？`}
            body={RETRY_BODY}
            confirmLabel="やり直す"
            tone="primary"
            blocked={blocked}
            onConfirm={() => void confirm()}
            onCancel={() => setPending(null)}
          />
        ) : (
          <ConfirmDialog
            title={`搬送 #${target.number} を取りやめますか？`}
            body={CANCEL_BODY[target.status.stage]}
            confirmLabel="取りやめる"
            tone="danger"
            blocked={blocked}
            onConfirm={() => void confirm()}
            onCancel={() => setPending(null)}
          />
        ))}
    </>
  );
}
