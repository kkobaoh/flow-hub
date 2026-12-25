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
        マップ全体
      </h2>
      <p className={note}>パネルを押すと、そのパネルを直せます。</p>
      <div className="flex items-end gap-2">
        <div className="min-w-0 flex-1">
          <TextField label="パネルの一辺" unit="mm" numeric value={size} onChange={setSize} />
        </div>
        <button
          type="button"
          disabled={!allowed || !ok || Number(size) === draft.layout.panelSizeMm}
          onClick={() => onChange({ ...draft, layout: { ...draft.layout, panelSizeMm: Number(size) } })}
          className={plainButton}
        >
          当てる
        </button>
      </div>
      {!ok && <p className={note}>パネルの一辺は、1 以上の整数（mm）で入れてください。</p>}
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
  const range = min !== undefined && max !== undefined ? `${min}〜${max} の整数` : min !== undefined ? `${min} 以上の整数` : '整数';
  return (
    <div className="flex flex-col gap-1">
      <div className="flex items-end gap-2">
        <div className="min-w-0 flex-1">
          <TextField label={label} unit={unit} numeric value={text} onChange={setText} />
        </div>
        <button type="button" disabled={disabled || !ok || same} onClick={() => onApply(empty ? null : value)} className={plainButton}>
          当てる
        </button>
      </div>
      {!ok && <p className={note}>{`${label}は、${range}で入れてください。`}</p>}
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
        選んだパネル：<span className="font-number text-xl">{id}</span>
      </h2>
      <div className="flex flex-col gap-1">
        <div className="flex items-end gap-2">
          <div className="min-w-0 flex-1">
            <TextField label="パネルの ID" value={name} onChange={setName} />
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
            ID を直す
          </button>
        </div>
        {renameError !== null && <p className="m-0 text-[13px] font-bold text-attention">{renameError}</p>}
      </div>
      <label className="flex flex-col gap-1.5 text-sm font-bold">
        種類
        <select aria-label="種類" value={panel.type} disabled={!allowed} onChange={(e) => onChange(setPanelType(draft, id, e.target.value as PanelType))} className={field}>
          {(Object.keys(panelTypeLabel) as PanelType[]).map((t) => (
            <option key={t} value={t}>
              {panelTypeLabel[t]}
            </option>
          ))}
        </select>
      </label>
      {(panel.type === 'Transfer' || panel.type === 'SpecialTransfer') && <p className="m-0 text-sm">受け渡しの相手：{partner?.id ?? 'なし（消耗品の構成で決めます）'}</p>}
      <label className="flex min-h-11 items-center gap-2 text-[15px]">
        <input
          type="checkbox"
          checked={panel.hasChargingPin}
          disabled={!allowed || !pinAllowed}
          onChange={(e) => onChange(updatePanel(draft, id, (p) => ({ ...p, hasChargingPin: e.target.checked })))}
          className="size-5 accent-graphite"
        />
        充電ピンあり{pinAllowed ? '' : '（このパネルには付けられません）'}
      </label>
      {panel.type === 'SpecialTransfer' && (
        <IntInput
          label="キャリアを下ろす角度"
          unit="北が0度、時計回り"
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
          label="十字のずれ（東）"
          unit="mm"
          initial={panel.crossOffsetMm.x}
          disabled={!allowed}
          onApply={(v) => onChange(updatePanel(draft, id, (p) => ({ ...p, crossOffsetMm: { ...p.crossOffsetMm, x: v ?? 0 } })))}
        />
        <IntInput
          label="十字のずれ（南）"
          unit="mm"
          initial={panel.crossOffsetMm.y}
          disabled={!allowed}
          onApply={(v) => onChange(updatePanel(draft, id, (p) => ({ ...p, crossOffsetMm: { ...p.crossOffsetMm, y: v ?? 0 } })))}
        />
      </div>

      <div className="flex flex-col gap-2">
        <h3 className="m-0 text-sm font-bold text-ink-muted">つながり</h3>
        {links.length === 0 && <p className={note}>つながりはありません。「つなぐ」で隣のパネルとつなぎます。</p>}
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
                <span className="font-bold">{view.other} へ</span>
                <button type="button" disabled={!allowed} onClick={() => onChange(removeConnection(draft, c))} className={plainButton}>
                  外す
                </button>
              </div>
              <IntInput label={`${view.other} までの距離`} unit="mm" initial={c.distanceMm} min={1} disabled={!allowed} onApply={(v) => onChange(setConnection(draft, c, id, { distanceMm: v ?? c.distanceMm }))} />
              <IntInput label={`${view.other} へ進む向き`} unit="度" initial={view.heading} min={0} max={359} disabled={!allowed} onApply={(v) => onChange(setConnection(draft, c, id, { heading: v ?? view.heading }))} />
              <label className="flex min-h-11 items-center gap-2 text-[14px]">
                <input
                  type="checkbox"
                  checked={c.oneWay}
                  disabled={!allowed || fixedTwoWay}
                  onChange={(e) => onChange(setConnection(draft, c, id, { oneWay: e.target.checked }))}
                  className="size-5 accent-graphite"
                />
                一方通行（{c.from} から {c.to} へだけ）{fixedTwoWay ? '：受け渡し・待機パネルへのつながりは、一方通行にできません' : ''}
              </label>
            </div>
          );
        })}
      </div>

      {partner !== undefined && <OutlineEditor key={partner.id} draft={draft} panel={id} equipment={partner.id} allowed={allowed} onChange={onChange} />}

      {height !== undefined && (
        <div className="flex flex-col gap-2 border-t border-line pt-3">
          <h3 className="m-0 text-sm font-bold text-ink-muted">キャリアの高さ（下書きとは別に、保存するとすぐ使います）</h3>
          <p className={note}>
            {height === null
              ? '設定なし（AGV が測ります）'
              : `${height.heightMm} mm（${height.source === 'measured' ? 'AGV が測った値' : '手入力した値'}、${dateTimeOf(height.at)}）`}
          </p>
          <div className="flex items-end gap-2">
            <div className="min-w-0 flex-1">
              <TextField label="キャリアの高さ" unit="mm" numeric placeholder="空なら AGV が測る" value={heightText} onChange={setHeightText} />
            </div>
            <button
              type="button"
              disabled={!canSetHeight || !heightOk || heightSending}
              onClick={() => void saveHeight(heightText.trim() === '' ? null : Number(heightText))}
              className={plainButton}
            >
              高さを保存する
            </button>
          </div>
          {!heightOk && <p className={note}>キャリアの高さは、1 以上の整数（mm）で入れてください。</p>}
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
    ['x', '左（東へ）'],
    ['y', '上（南へ）'],
    ['width', '幅'],
    ['height', '奥行き'],
  ];
  return (
    <div className="flex flex-col gap-2 border-t border-line pt-3">
      <h3 className="m-0 text-sm font-bold text-ink-muted">{equipment} の外形（mm。マップの左上が 0）</h3>
      <div className="grid grid-cols-2 gap-2">
        {fields.map(([key, label]) => (
          <TextField key={key} label={`外形の${label}`} numeric value={text[key]} onChange={(v) => setText((t) => ({ ...t, [key]: v }))} />
        ))}
      </div>
      {!ok && <p className={note}>左と上は整数、幅と奥行きは 1 以上の整数で、すべて入れてください。</p>}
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
          外形を当てる
        </button>
      </div>
    </div>
  );
}
