import { say, sayEach } from '../../shared/i18n/language';
import { needsPermission, offlineText } from '../../shared/utils/sendBlocked';
import { useState } from 'react';
import type { RunIndicator } from './systemStatus';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';

export interface RunSwitchProps {
  /** 運転状態。わからないときは、どちらも押されていない形にして、押せなくする。 */
  readonly run: RunIndicator;
  /** 押せなくするわけ：サーバーとつながっていない、操作を送って結果を待っている。なければ null。 */
  readonly blocked: 'offline' | 'sending' | null;
  readonly canStart?: boolean;
  readonly canStop?: boolean;
  /** 確かめたうえで、スタートにする。 */
  readonly onStart: () => void;
  /** 確かめたうえで、停止にする。 */
  readonly onStop: () => void;
}

type Asking = 'start' | 'stop' | null;

const confirmTexts = sayEach({
  stop: {
    title: { ja: '運転を停止しますか', en: 'Stop the system?' },
    body: { ja: '新しい搬送を割り当てなくなり、走っている搬送は一時停止します。AGV は、近くの待機パネルなどへ移って止まります。マニュアル操作は、停止のあいだも使えます。', en: 'No new transports will be assigned, and running transports are paused. AGVs move to a nearby standby panel or similar and stop. Manual operation remains available while stopped.' },
    label: { ja: '停止する', en: 'Stop' },
    tone: 'neutral',
  },
  start: {
    title: { ja: '運転をスタートしますか', en: 'Start the system?' },
    body: { ja: '搬送の割り当てを始めます。一時停止していた搬送は、続きから走ります。', en: 'Transport assignment begins. Paused transports continue from where they stopped.' },
    label: { ja: 'スタートする', en: 'Start' },
    tone: 'primary',
  },
});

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
  // 押せないときは、そのわけを切り替えのそばに出す。どちらの操作権限もなければ、待っても押せるようにならないので、それを先に出す
  const lockedNote =
    blocked === 'offline'
      ? offlineText(say({ ja: '切り替えられません', en: 'the system cannot be started or stopped' }))
      : blocked === 'sending'
        ? say({ ja: '切り替えを送って、結果を待っています。', en: 'Sent. Waiting for the result.' })
        : run === 'unknown'
          ? say({ ja: '運転状態を確かめているので、まだ切り替えられません。', en: 'The run status is still being checked, so it cannot be changed yet.' })
          : null;
  const permissionNote = !canStart ? needsPermission(say({ ja: 'スタート', en: 'Starting the system' })) : !canStop ? needsPermission(say({ ja: '停止', en: 'Stopping the system' })) : null;
  const note = !canStart && !canStop ? needsPermission(say({ ja: '運転の切り替え', en: 'Starting and stopping' })) : (lockedNote ?? permissionNote);

  return (
    <>
      <div role="group" aria-label={say({ ja: '運転状態', en: 'Run status' })} className="flex items-center gap-1.5 rounded-[10px] bg-graphite p-2">
        <span className="px-1 text-[13px] text-header-muted">{say({ ja: '運転', en: 'System' })}</span>
        <button
          type="button"
          aria-pressed={running}
          disabled={locked || !canStart}
          onClick={() => run === 'stopped' && setAsking('start')}
          className={`${side} ${running ? 'bg-running text-white' : 'bg-transparent text-header-muted'}`}
        >
          {say({ ja: 'スタート', en: 'Start' })}
        </button>
        <button
          type="button"
          aria-pressed={run === 'stopped'}
          disabled={locked || !canStop}
          onClick={() => running && setAsking('stop')}
          className={`${side} ${run === 'stopped' ? 'bg-paper text-graphite' : 'bg-transparent text-header-muted'}`}
        >
          {say({ ja: '停止', en: 'Stop' })}
        </button>
      </div>
      {note !== null && <p className="m-0 mt-1 max-w-60 rounded-md bg-paper/90 px-2 py-1 text-right text-xs text-graphite">{note}</p>}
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
