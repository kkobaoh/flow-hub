import { say, noted, listSeparator } from '../../../shared/i18n/language';
import { useState } from 'react';
import { field, note, plainButton, TextField } from '../../../shared/components/forms';
import { Notice } from '../../../shared/components/Notice';
import { dateTimeOf } from '../../../shared/utils/dateTime';
import { isPositiveWholeNumber } from '../../../shared/utils/numberInput';
import { useCommand } from '../../../shared/utils/useCommand';
import type { CarrierHeight } from '../api/mapDraft';
import type { Rect } from '../drawing';
import { connectionView, panelTypeLabel, removeConnection, renamePanel, setConnection, setLoweringHeading, setPanelType, updatePanel, type MapDraft } from '../mapEdit';
import { heading, type Panel, type PanelId, type PanelType } from '../model';

const INTEGER = /^-?\d+$/;

/** パネルを選んでいないときの欄。マップ全体（パネルの一辺）を直す。 */
export function MapSettings({ draft, allowed, onChange }: { readonly draft: MapDraft; readonly allowed: boolean; readonly onChange: (d: MapDraft) => void }) {
  const [size, setSize] = useState(String(draft.layout.panelSizeMm));
  const ok = isPositiveWholeNumber(size);
  return (
    <>
      <h2 id="prop-title" className="m-0 text-lg font-bold">
        {say({ ja: 'マップ全体', en: 'Whole map' })}
      </h2>
      <p className={note}>{say({ ja: 'パネルを押すと、そのパネルを直せます。', en: 'Press a panel to edit it.' })}</p>
      <div className="flex items-end gap-2">
        <div className="min-w-0 flex-1">
          <TextField label={say({ ja: 'パネルの一辺', en: 'Panel side' })} unit="mm" numeric value={size} onChange={setSize} />
        </div>
        <button
          type="button"
          disabled={!allowed || !ok || Number(size) === draft.layout.panelSizeMm}
          onClick={() => onChange({ ...draft, layout: { ...draft.layout, panelSizeMm: Number(size) } })}
          className={plainButton}
        >
          {say({ ja: '当てる', en: 'Apply' })}
        </button>
      </div>
      {!ok && <p className={note}>{say({ ja: 'パネルの一辺は、1 以上の整数（mm）で入れてください。', en: 'Enter a whole number of 1 or more (mm) for the panel side.' })}</p>}
    </>
  );
}

/** 整数を入れて「当てる」と、下書きに入れる欄。 */
function IntInput({
  label,
  unit,
  initial,
  min,
  max,
  allowEmpty = false,
  disabled,
  onApply,
}: {
  readonly label: string;
  readonly unit?: string | undefined;
  readonly initial: number | null;
  readonly min?: number;
  readonly max?: number;
  readonly allowEmpty?: boolean;
  readonly disabled: boolean;
  readonly onApply: (value: number | null) => void;
}) {
  const [text, setText] = useState(initial === null ? '' : String(initial));
  const empty = text.trim() === '';
  const value = Number(text);
  const ok = empty ? allowEmpty : INTEGER.test(text.trim()) && (min === undefined || value >= min) && (max === undefined || value <= max);
  const same = empty ? initial === null : value === initial;
  const range = min !== undefined && max !== undefined ? say({ ja: `${min}〜${max} の整数`, en: `a whole number from ${min} to ${max}` }) : min !== undefined ? say({ ja: `${min} 以上の整数`, en: `a whole number of ${min} or more` }) : say({ ja: '整数', en: 'a whole number' });
  return (
    <div className="flex flex-col gap-1">
      <div className="flex items-end gap-2">
        <div className="min-w-0 flex-1">
          <TextField label={label} unit={unit} numeric value={text} onChange={setText} />
        </div>
        <button type="button" disabled={disabled || !ok || same} onClick={() => onApply(empty ? null : value)} className={plainButton}>
          {say({ ja: '当てる', en: 'Apply' })}
        </button>
      </div>
      {!ok && <p className={note}>{say({ ja: `${label}は、${range}で入れてください。`, en: `${label}: enter ${range}.` })}</p>}
    </div>
  );
}

/** 選んだパネルの欄。ID、種類、充電ピン、つながり、外形と、キャリアの高さを直す。 */
export function PanelEditor({
  draft,
  panel,
  canSetHeight,
  allowed,
  equipment,
  height,
  onChange,
  onRenamed,
  onSaveHeight,
}: {
  readonly draft: MapDraft;
  readonly panel: Panel;
  readonly canSetHeight: boolean;
  readonly allowed: boolean;
  readonly equipment: readonly { readonly id: string; readonly panel: string }[];
  readonly height: CarrierHeight | null | undefined;
  readonly onChange: (d: MapDraft) => void;
  readonly onRenamed: (id: PanelId) => void;
  readonly onSaveHeight: (panel: string, heightMm: number | null) => Promise<string | null>;
}) {
  const { id } = panel;
  const [name, setName] = useState<string>(id);
  const [renameError, setRenameError] = useState<string | null>(null);
  const [heightText, setHeightText] = useState(height ? String(height.heightMm) : '');
  const partner = equipment.find((e) => e.panel === id);
  const pinAllowed = panel.type === 'Transfer' || panel.type === 'Standby';
  const links = draft.layout.connections.filter((c) => c.from === id || c.to === id);
  const heightOk = heightText.trim() === '' || isPositiveWholeNumber(heightText);
  // 高さは、送って結果を待つあいだは押せなくし、断られたら理由を出す（次に送ったら消す）
  const { sending: heightSending, notice: heightNotice, send: sendHeight } = useCommand();
  const saveHeight = (mm: number | null) => sendHeight(() => onSaveHeight(id, mm));

  return (
    <>
      <h2 id="prop-title" className="m-0 text-lg font-bold">
        {say({ ja: '選んだパネル：', en: 'Selected panel: ' })}<span className="font-number text-xl">{id}</span>
      </h2>
      <div className="flex flex-col gap-1">
        <div className="flex items-end gap-2">
          <div className="min-w-0 flex-1">
            <TextField label={say({ ja: 'パネルの ID', en: 'Panel ID' })} value={name} onChange={setName} />
          </div>
          <button
            type="button"
            disabled={!allowed || name.trim() === id}
            onClick={() => {
              const r = renamePanel(
                draft,
                id,
                name,
                equipment.map((e) => e.panel),
              );
              if (r.kind === 'refused') {
                setRenameError(r.reason);
              } else {
                onChange(r.draft);
                onRenamed(name.trim() as PanelId);
              }
            }}
            className={plainButton}
          >
            {say({ ja: 'ID を直す', en: 'Change ID' })}
          </button>
        </div>
        {renameError !== null && <p className="m-0 text-[13px] font-bold text-attention">{renameError}</p>}
      </div>
      <label className="flex flex-col gap-1.5 text-sm font-bold">
        {say({ ja: '種類', en: 'Type' })}
        <select aria-label={say({ ja: '種類', en: 'Type' })} value={panel.type} disabled={!allowed} onChange={(e) => onChange(setPanelType(draft, id, e.target.value as PanelType))} className={field}>
          {(Object.keys(panelTypeLabel) as PanelType[]).map((t) => (
            <option key={t} value={t}>
              {panelTypeLabel[t]}
            </option>
          ))}
        </select>
      </label>
      {(panel.type === 'Transfer' || panel.type === 'SpecialTransfer') && <p className="m-0 text-sm">{say({ ja: `受け渡しの相手：${partner?.id ?? say({ ja: 'なし（消耗品の構成で決めます）', en: 'none (set in consumable configuration)' })}`, en: `Transfer partner: ${partner?.id ?? say({ ja: 'なし（消耗品の構成で決めます）', en: 'none (set in consumable configuration)' })}` })}</p>}
      <label className="flex min-h-11 items-center gap-2 text-[15px]">
        <input
          type="checkbox"
          checked={panel.hasChargingPin}
          disabled={!allowed || !pinAllowed}
          onChange={(e) => onChange(updatePanel(draft, id, (p) => ({ ...p, hasChargingPin: e.target.checked })))}
          className="size-5 accent-graphite"
        />
        {say({ ja: `充電ピンあり${pinAllowed ? '' : say({ ja: '（このパネルには付けられません）', en: ' (not allowed on this panel)' })}`, en: `Has charging pin${pinAllowed ? '' : say({ ja: '（このパネルには付けられません）', en: ' (not allowed on this panel)' })}` })}
      </label>
      {panel.type === 'SpecialTransfer' && (
        <IntInput
          label={say({ ja: 'キャリアを下ろす角度', en: 'Carrier lowering angle' })}
          unit={say({ ja: '北が0度、時計回り', en: 'North is 0 degrees, clockwise' })}
          initial={panel.carrierLoweringHeading ?? null}
          min={0}
          max={359}
          allowEmpty
          disabled={!allowed}
          onApply={(v) => onChange(setLoweringHeading(draft, id, v === null ? null : heading(v)))}
        />
      )}
      <div className="flex flex-col gap-2">
        <IntInput
          label={say({ ja: '十字のずれ（東）', en: 'Cross offset (east)' })}
          unit="mm"
          initial={panel.crossOffsetMm.x}
          disabled={!allowed}
          onApply={(v) => onChange(updatePanel(draft, id, (p) => ({ ...p, crossOffsetMm: { ...p.crossOffsetMm, x: v ?? 0 } })))}
        />
        <IntInput
          label={say({ ja: '十字のずれ（南）', en: 'Cross offset (south)' })}
          unit="mm"
          initial={panel.crossOffsetMm.y}
          disabled={!allowed}
          onApply={(v) => onChange(updatePanel(draft, id, (p) => ({ ...p, crossOffsetMm: { ...p.crossOffsetMm, y: v ?? 0 } })))}
        />
      </div>

      <div className="flex flex-col gap-2">
        <h3 className="m-0 text-sm font-bold text-ink-muted">{say({ ja: 'つながり', en: 'Connections' })}</h3>
        {links.length === 0 && <p className={note}>{say({ ja: 'つながりはありません。「つなぐ」で隣のパネルとつなぎます。', en: 'There are no connections. Use "Connect" to connect it with a neighboring panel.' })}</p>}
        {links.map((c) => {
          const view = connectionView(c, id);
          // 受け渡し・待機パネルへのつながりは、一方通行にできない
          const fixedTwoWay = [c.from, c.to].some((x) => {
            const t = draft.layout.panels.find((p) => p.id === x)?.type;
            return t === 'Transfer' || t === 'Standby';
          });
          return (
            <div key={`${c.from}-${c.to}`} className="flex flex-col gap-2 rounded-lg border border-line bg-white p-2.5">
              <div className="flex items-center justify-between gap-2">
                <span className="font-bold">{say({ ja: `${view.other} へ`, en: `To ${view.other}` })}</span>
                <button type="button" disabled={!allowed} onClick={() => onChange(removeConnection(draft, c))} className={plainButton}>
                  {say({ ja: '外す', en: 'Remove' })}
                </button>
              </div>
              <IntInput label={say({ ja: `${view.other} までの距離`, en: `Distance to ${view.other}` })} unit="mm" initial={c.distanceMm} min={1} disabled={!allowed} onApply={(v) => onChange(setConnection(draft, c, id, { distanceMm: v ?? c.distanceMm }))} />
              <IntInput label={say({ ja: `${view.other} へ進む向き`, en: `Direction to ${view.other}` })} unit={say({ ja: '度', en: 'deg' })} initial={view.heading} min={0} max={359} disabled={!allowed} onApply={(v) => onChange(setConnection(draft, c, id, { heading: v ?? view.heading }))} />
              <label className="flex min-h-11 items-center gap-2 text-[14px]">
                <input
                  type="checkbox"
                  checked={c.oneWay}
                  disabled={!allowed || fixedTwoWay}
                  onChange={(e) => onChange(setConnection(draft, c, id, { oneWay: e.target.checked }))}
                  className="size-5 accent-graphite"
                />
                {say({ ja: `一方通行（${c.from} から ${c.to} へだけ）${fixedTwoWay ? say({ ja: '：受け渡し・待機パネルへのつながりは、一方通行にできません', en: ': connections to transfer and standby panels cannot be one-way' }) : ''}`, en: `One way (only ${c.from} to ${c.to})${fixedTwoWay ? say({ ja: '：受け渡し・待機パネルへのつながりは、一方通行にできません', en: ': connections to transfer and standby panels cannot be one-way' }) : ''}` })}
              </label>
            </div>
          );
        })}
      </div>

      {partner !== undefined && <OutlineEditor key={partner.id} draft={draft} panel={id} equipment={partner.id} allowed={allowed} onChange={onChange} />}

      {height !== undefined && (
        <div className="flex flex-col gap-2 border-t border-line pt-3">
          <h3 className="m-0 text-sm font-bold text-ink-muted">{say({ ja: 'キャリアの高さ（下書きとは別に、保存するとすぐ使います）', en: 'Carrier height (separate from the draft; used as soon as it is saved)' })}</h3>
          <p className={note}>
            {height === null
              ? say({ ja: '設定なし（AGV が測ります）', en: 'not set (the AGV measures it)' })
              : noted(`${height.heightMm} mm`, [height.source === 'measured' ? say({ ja: 'AGV が測った値', en: 'measured by an AGV' }) : say({ ja: '手入力した値', en: 'entered manually' }), dateTimeOf(height.at)].join(listSeparator()))}
          </p>
          <div className="flex items-end gap-2">
            <div className="min-w-0 flex-1">
              <TextField label={say({ ja: 'キャリアの高さ', en: 'Carrier height' })} unit="mm" numeric placeholder={say({ ja: '空なら AGV が測る', en: 'empty: measured by an AGV' })} value={heightText} onChange={setHeightText} />
            </div>
            <button
              type="button"
              disabled={!canSetHeight || !heightOk || heightSending}
              onClick={() => void saveHeight(heightText.trim() === '' ? null : Number(heightText))}
              className={plainButton}
            >
              {say({ ja: '高さを保存する', en: 'Save height' })}
            </button>
          </div>
          {!heightOk && <p className={note}>{say({ ja: 'キャリアの高さは、1 以上の整数（mm）で入れてください。', en: 'Enter a whole number of 1 or more (mm) for the carrier height.' })}</p>}
          <Notice text={heightNotice} />
        </div>
      )}
    </>
  );
}

function OutlineEditor({
  draft,
  panel,
  equipment,
  allowed,
  onChange,
}: {
  readonly draft: MapDraft;
  /** 外形を当てる受け渡しパネル（外形は、受け渡しパネルごとに持つ）。 */
  readonly panel: string;
  readonly equipment: string;
  readonly allowed: boolean;
  readonly onChange: (d: MapDraft) => void;
}) {
  const current = draft.outlines[panel];
  const [text, setText] = useState(() => ({
    x: current ? String(current.x) : '',
    y: current ? String(current.y) : '',
    width: current ? String(current.width) : '',
    height: current ? String(current.height) : '',
  }));
  const ok = INTEGER.test(text.x.trim()) && INTEGER.test(text.y.trim()) && isPositiveWholeNumber(text.width) && isPositiveWholeNumber(text.height);
  const fields: readonly (readonly [keyof typeof text, string])[] = [
    ['x', say({ ja: '左（東へ）', en: 'Left (eastward)' })],
    ['y', say({ ja: '上（南へ）', en: 'Top (southward)' })],
    ['width', say({ ja: '幅', en: 'Width' })],
    ['height', say({ ja: '奥行き', en: 'Depth' })],
  ];
  return (
    <div className="flex flex-col gap-2 border-t border-line pt-3">
      <h3 className="m-0 text-sm font-bold text-ink-muted">{say({ ja: `${equipment} の外形（mm。マップの左上が 0）`, en: `Outline of ${equipment} (mm; the top left of the map is 0)` })}</h3>
      <div className="grid grid-cols-2 gap-2">
        {fields.map(([key, label]) => (
          <TextField key={key} label={say({ ja: `外形の${label}`, en: `Outline: ${label}` })} numeric value={text[key]} onChange={(v) => setText((t) => ({ ...t, [key]: v }))} />
        ))}
      </div>
      {!ok && <p className={note}>{say({ ja: '左と上は整数、幅と奥行きは 1 以上の整数で、すべて入れてください。', en: 'Fill in all fields: whole numbers for left and top, whole numbers of 1 or more for width and depth.' })}</p>}
      <div>
        <button
          type="button"
          disabled={!allowed || !ok}
          onClick={() => {
            const outline: Rect = { x: Number(text.x), y: Number(text.y), width: Number(text.width), height: Number(text.height) };
            onChange({ ...draft, outlines: { ...draft.outlines, [panel]: outline } });
          }}
          className={plainButton}
        >
          {say({ ja: '外形を当てる', en: 'Apply outline' })}
        </button>
      </div>
    </div>
  );
}
