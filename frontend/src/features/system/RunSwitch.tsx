import { useState } from 'react';
import type { RunIndicator } from './systemStatus';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';

/** 運転の切り替えを、送れないわけ。 */
export type RunSwitchBlock = 'offline' | 'sending';

const blockedTexts: Readonly<Record<RunSwitchBlock, string>> = {
  offline: 'サーバーとつながっていないので、切り替えられません。',
  sending: '切り替えを送って、結果を待っています。',
};

export interface RunSwitchProps {
  /** 運転状態。わからないときは、どちらも押されていない形にして、押せなくする。 */
  readonly run: RunIndicator;
  /** 切り替えられないわけ（サーバーとつながっていない、送った切り替えの結果を待っている）。切り替えられるなら null。 */
  readonly blocked: RunSwitchBlock | null;
  readonly canStart?: boolean;
  readonly canStop?: boolean;
  /** 確かめたうえで、スタートにする。 */
  readonly onStart: () => void;
  /** 確かめたうえで、停止にする。 */
  readonly onStop: () => void;
}

type Asking = 'start' | 'stop' | null;

const confirmTexts = {
  stop: {
    title: '運転を停止しますか',
    body: '新しい搬送を割り当てなくなり、走っている搬送は一時停止します。AGV は、近くの待機パネルなどへ移って止まります。マニュアル操作は、停止のあいだも使えます。',
    label: '停止する',
    tone: 'neutral',
  },
  start: {
    title: '運転をスタートしますか',
    body: '搬送の割り当てを始めます。一時停止していた搬送は、続きから走ります。',
    label: 'スタートする',
    tone: 'primary',
  },
} as const;

const side = 'min-h-11 rounded-md px-4 disabled:cursor-not-allowed disabled:opacity-60 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus';

/** 運転のスタート・停止の切り替え。システム全体に効くので、確かめる画面を出してから切り替える。 */
export function RunSwitch({ run, blocked, canStart = true, canStop = true, onStart, onStop }: RunSwitchProps) {
  const [asking, setAsking] = useState<Asking>(null);
  const locked = blocked !== null || run === 'unknown';
  // 確かめている途中で押せなくなったら（つながりが切れた、パーミッションを失った、ほかの人が先に切り替えた）、確かめる画面も閉じる
  if (asking !== null && (locked || (asking === 'start' ? !canStart || run !== 'stopped' : !canStop || run !== 'running'))) {
    setAsking(null);
  }
  const texts = asking ? confirmTexts[asking] : null;
  const running = run === 'running';
  // 押せないときは、そのわけを切り替えのそばに出す
  const permissionNote =
    !canStart && !canStop
      ? '運転の切り替えには、操作権限が必要です。'
      : !canStart
        ? 'スタートには、操作権限が必要です。'
        : !canStop
          ? '停止には、操作権限が必要です。'
          : null;
  // どちらの操作もできない人には、つながりのわけより、パーミッションのわけを先に出す（つながっても押せないため）
  const note =
    !canStart && !canStop
      ? permissionNote
      : blocked !== null
        ? blockedTexts[blocked]
        : run === 'unknown'
          ? '運転状態がまだ届いていないので、切り替えられません。'
          : permissionNote;

  return (
    <>
      <div role="group" aria-label="運転状態" className="flex items-center gap-1.5 rounded-[10px] bg-graphite p-2">
        <span className="px-1 text-[13px] text-header-muted">運転</span>
        <button
          type="button"
          aria-pressed={running}
          disabled={locked || !canStart}
          onClick={() => run === 'stopped' && setAsking('start')}
          className={`${side} ${running ? 'bg-running text-white' : 'bg-transparent text-header-muted'}`}
        >
          スタート
        </button>
        <button
          type="button"
          aria-pressed={run === 'stopped'}
          disabled={locked || !canStop}
          onClick={() => running && setAsking('stop')}
          className={`${side} ${run === 'stopped' ? 'bg-paper text-graphite' : 'bg-transparent text-header-muted'}`}
        >
          停止
        </button>
      </div>
      {note !== null && <p data-run-switch-note="" className="m-0 mt-1 max-w-60 rounded-md bg-paper/90 px-2 py-1 text-right text-xs text-graphite">{note}</p>}
      {asking && texts && (
        <ConfirmDialog
          title={texts.title}
          body={texts.body}
          confirmLabel={texts.label}
          tone={texts.tone}
          onCancel={() => setAsking(null)}
          onConfirm={() => {
            setAsking(null);
            if (asking === 'start') {
              onStart();
            } else {
              onStop();
            }
          }}
        />
      )}
    </>
  );
}
