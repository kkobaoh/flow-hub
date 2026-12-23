import { useEffect, useId, useRef, useState } from 'react';
import { heading as toHeading, type PanelId } from '../routing/model';
import type { AgvPose } from './api/agvCommands';
import type { DestinationOption } from './ManualPanel';
import { CARDINALS } from './agv';
import { useEditing } from '../../shared/utils/editing';

export interface PositionDialogProps {
  readonly title: string;
  /** 決めるボタンの文言（「位置リセットする」など）。 */
  readonly confirmLabel: string;
  /** 選べるパネル。 */
  readonly panels: readonly DestinationOption[];
  /** 最初から選んでおく位置（今わかっている位置）。わからなければ null。 */
  readonly initial: AgvPose | null;
  readonly onConfirm: (position: AgvPose) => void;
  readonly onCancel: () => void;
}

const buttonBase =
  'min-h-11 rounded-lg px-4.5 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-offset-2 focus-visible:outline-focus disabled:cursor-not-allowed disabled:opacity-50';
const selectClass = 'min-h-11 rounded-lg border border-control-border bg-white px-2.5 text-[15px] text-graphite focus-visible:outline-3 focus-visible:outline-focus';

/**
 * AGV の位置（パネルと向き）を選んで決める、確かめる画面。位置リセットと、切り離しから戻すときに出す。
 * AGV は十字の上で、ラインの向きにいるので、向きは 0・90・180・270 度から選ぶ。
 */
export function PositionDialog({ title, confirmLabel, panels, initial, onConfirm, onCancel }: PositionDialogProps) {
  const titleId = useId();
  const bodyId = useId();
  const cancelRef = useRef<HTMLButtonElement>(null);
  useEditing();
  const [panel, setPanel] = useState<string>(initial !== null && panels.some((p) => p.id === initial.panel) ? initial.panel : '');
  // 向きは、今わかっている向きが 0・90・180・270 度のどれかのときだけ選んでおく。斜めのときやわからないときは未選択（docs/screens.md）
  const [direction, setDirection] = useState<string>(initial !== null && initial.heading % 90 === 0 ? String(initial.heading) : '');

  useEffect(() => {
    cancelRef.current?.focus();
  }, []);

  const chosen = panels.find((p) => p.id === panel);
  // 行き止まりのパネルは、前進でだけ入り、後退でだけ出て、回転できないので、向きは入ってくる向きだけ（サーバーもほかの向きは断る）
  const fixed = chosen?.deadEndHeading;
  const choices = fixed === undefined ? CARDINALS : CARDINALS.filter(([deg]) => deg === fixed);
  const effective = fixed === undefined ? direction : String(fixed);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-graphite/55 p-4">
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby={titleId}
        aria-describedby={bodyId}
        onKeyDown={(e) => {
          if (e.key === 'Escape') {
            onCancel();
          }
        }}
        className="flex w-full max-w-[440px] flex-col gap-3 rounded-xl bg-paper p-6 text-graphite"
      >
        <h2 id={titleId} className="m-0 text-xl font-bold">
          {title}
        </h2>
        <p id={bodyId} className="m-0 text-[15px] leading-relaxed">
          AGV を手で十字の上まで動かしてから、いるパネルと向きを選んでください。ほかの AGV が予約しているパネルは選べません。
        </p>
        <div className="grid grid-cols-[max-content_1fr] items-center gap-x-3 gap-y-2">
          <label className="text-[13px] font-bold" htmlFor={`${titleId}-panel`}>
            パネル
          </label>
          <select id={`${titleId}-panel`} aria-label="パネル" value={panel} onChange={(e) => setPanel(e.target.value)} className={selectClass}>
            <option value="">選んでください</option>
            {panels.map((p) => (
              <option key={p.id} value={p.id}>
                {p.label}
              </option>
            ))}
          </select>
          <label className="text-[13px] font-bold" htmlFor={`${titleId}-heading`}>
            向き
          </label>
          <select id={`${titleId}-heading`} aria-label="向き" value={effective} onChange={(e) => setDirection(e.target.value)} className={selectClass}>
            {fixed === undefined && <option value="">選んでください</option>}
            {choices.map(([deg, dir]) => (
              <option key={deg} value={deg}>
                {deg}°（{dir}）
              </option>
            ))}
          </select>
        </div>
        {fixed !== undefined && (
          <p className="m-0 text-xs text-ink-muted">行き止まりのパネルなので、向きは入ってくる向き（{fixed}°）です。後退でだけ出て、回転できません。</p>
        )}
        <div className="mt-2 flex flex-wrap justify-end gap-2">
          <button ref={cancelRef} type="button" onClick={onCancel} className={`${buttonBase} border border-control-border bg-white text-graphite`}>
            やめる
          </button>
          <button
            type="button"
            disabled={chosen === undefined || effective === ''}
            onClick={() => {
              if (chosen !== undefined && effective !== '') {
                onConfirm({ panel: chosen.id as PanelId, heading: toHeading(Number(effective)) });
              }
            }}
            className={`${buttonBase} bg-graphite text-white`}
          >
            {confirmLabel}
          </button>
        </div>
      </div>
    </div>
  );
}
