import { say, noted } from '../../shared/i18n/language';
import { field } from '../../shared/components/forms';
import { useEffect, useId, useRef, useState } from 'react';
import { heading as toHeading, type PanelId } from '../routing/model';
import type { AgvPose } from './api/agvCommands';
import type { DestinationOption } from './ManualPanel';
import { CARDINALS } from './agv';
import { useEditing } from '../../shared/utils/editing';
import { dialogCancelButton, dialogConfirmButton, DialogFrame } from '../../shared/components/DialogFrame';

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
    <DialogFrame role="alertdialog" titleId={titleId} title={title} describedBy={bodyId} width="narrow" onCancel={onCancel}>
      <p id={bodyId} className="m-0 text-[15px] leading-relaxed">
        {say({ ja: 'AGV を手で十字の上まで動かしてから、いるパネルと向きを選んでください。ほかの AGV が予約しているパネルは選べません。', en: 'Move the AGV by hand onto a cross mark, then choose the panel it is on and its heading. Panels reserved by other AGVs cannot be chosen.' })}
      </p>
      <div className="grid grid-cols-[max-content_1fr] items-center gap-x-3 gap-y-2">
        <label className="text-[13px] font-bold" htmlFor={`${titleId}-panel`}>
          {say({ ja: 'パネル', en: 'Panel' })}
        </label>
        <select id={`${titleId}-panel`} aria-label={say({ ja: 'パネル', en: 'Panel' })} value={panel} onChange={(e) => setPanel(e.target.value)} className={field}>
          <option value="">{say({ ja: '選んでください', en: 'Choose' })}</option>
          {panels.map((p) => (
            <option key={p.id} value={p.id}>
              {p.label}
            </option>
          ))}
        </select>
        <label className="text-[13px] font-bold" htmlFor={`${titleId}-heading`}>
          {say({ ja: '向き', en: 'Heading' })}
        </label>
        <select id={`${titleId}-heading`} aria-label={say({ ja: '向き', en: 'Heading' })} value={effective} onChange={(e) => setDirection(e.target.value)} className={field}>
          {fixed === undefined && <option value="">{say({ ja: '選んでください', en: 'Choose' })}</option>}
          {choices.map(([deg, dir]) => (
            <option key={deg} value={deg}>
              {noted(`${deg}°`, dir)}
            </option>
          ))}
        </select>
      </div>
      {fixed !== undefined && (
        <p className="m-0 text-xs text-ink-muted">{say({ ja: `行き止まりのパネルなので、向きは入ってくる向き（${fixed}°）です。後退でだけ出て、回転できません。`, en: `This is a dead-end panel, so the heading is the entry heading (${fixed}°). The AGV can only leave backward and cannot rotate.` })}</p>
      )}
      <div className="mt-2 flex flex-wrap justify-end gap-2">
        <button ref={cancelRef} type="button" onClick={onCancel} className={dialogCancelButton}>
          {say({ ja: 'やめる', en: 'Cancel' })}
        </button>
        <button
          type="button"
          disabled={chosen === undefined || effective === ''}
          onClick={() => {
            if (chosen !== undefined && effective !== '') {
              onConfirm({ panel: chosen.id as PanelId, heading: toHeading(Number(effective)) });
            }
          }}
          className={`${dialogConfirmButton} bg-graphite`}
        >
          {confirmLabel}
        </button>
      </div>
    </DialogFrame>
  );
}
