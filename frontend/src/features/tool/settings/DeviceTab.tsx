import { say, labeled } from '../../../shared/i18n/language';
import { listSeparator } from '../../../shared/i18n/language';
import { slotName } from '../placeNames';
import { useState } from 'react';
import {
  deviceDeleteBlockedReason,
  deviceDraftOf,
  deviceProblem,
  draftSlotRanks,
  panelChoices,
  slotRankKey,
  withoutStocker,
  type DeviceConfig,
  type DeviceDraft,
  type SlotRank,
} from '../config';
import { sortById } from '../../../shared/utils/listing';
import { Choice, field, FormDialog, FormFooter, note, plainButton, td, TextField } from '../../../shared/components/forms';
import { RowButtons, Table, useDeleteConfirm, useEditDialog, usedPanels, saveBlocked, type TabProps } from './parts';
import { isWholeNumber } from '../../../shared/utils/numberInput';

/** 送る装置の構成。 */
type DeviceToSave = { readonly id: string; readonly panel: string; readonly slots: readonly number[]; readonly slotRanks: readonly SlotRank[]; readonly platePlaces: number; readonly kind: string };

/** 装置のタブ（受け渡しパネル、スロットのストッカー、プレートの置き場所、入れるスロットの優先順位）。 */
export function DeviceTab({ data, context }: TabProps) {
  // 開いているダイアログ（null なら閉じている。target が null なら加える）
  // 変える相手は ID だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const [editing, setEditing, save] = useEditDialog(context, (id) => data.devices.find((x) => x.id === id), (x) => x.id);
  const remove = useDeleteConfirm(context, (id) => {
    const d = data.devices.find((x) => x.id === id);
    return d === undefined ? 'gone' : deviceDeleteBlockedReason(d, data.deviceWorkSettings.some((w) => w.device === d.id));
  });
  const { canAdd, canEdit } = context.actions;
  return (
    <>
      <Table
        note={say({ ja: '装置ごとに、受け渡しパネルと、スロットのストッカー（グラインダーホイール）か、プレートの置き場所の枚数（ダイシングブレード・プリカットボード）を決めます。ワークだけを扱う装置は、どちらもなくてかまいません。1台に両方あってもかまいません。', en: 'For each device, set the transfer panel and either slot stockers (grinder wheels) or the number of plate places (dicing blades and precut boards). A device that handles only workpieces can have neither, and one device can have both.' })}
        addLabel={say({ ja: '装置を加える', en: 'Add device' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={[say({ ja: '装置', en: 'Device' }), say({ ja: '装置の種類', en: 'Device type' }), say({ ja: '受け渡しパネル', en: 'Transfer panel' }), say({ ja: 'スロットのストッカー', en: 'Slot stockers' }), say({ ja: 'プレートの置き場所', en: 'Plate places' }), say({ ja: '入れるスロットの優先順位', en: 'Slot priority' })]}
        notice={context.notice}
      >
        {sortById(data.devices).map((d) => (
            <tr key={d.id} className="border-b border-disabled-border">
              <td className={`${td} font-number text-[17px] font-bold`}>{d.id}</td>
              <td className={td}>{d.kind === '' ? '－' : d.kind}</td>
              <td className={td}>{d.panel}</td>
              <td className={td}>{d.slots.map((n, i) => say({ ja: `ストッカー${i + 1}：スロット ${n}`, en: `Stocker ${i + 1}: ${n} slots` })).join(listSeparator()) || '－'}</td>
              <td className={td}>{d.platePlaces === 0 ? '－' : say({ ja: `${d.platePlaces}枚`, en: `${d.platePlaces}` })}</td>
              <td className={td}>{ranksText(d)}</td>
              <td className="px-3 py-1.5">
                <RowButtons
                  context={context}
                  reason={deviceDeleteBlockedReason(d, data.deviceWorkSettings.some((w) => w.device === d.id))}
                  onChange={() => setEditing({ target: d })}
                  onDelete={() => remove.ask(say({ ja: '装置', en: 'device' }), d.id, { kind: 'deleteDevice', id: d.id })}
                />
              </td>
            </tr>
          ))}
      </Table>
      {remove.dialog}
      {editing !== null && (
        <DeviceDialog
          target={editing.target}
          existing={data.devices.map((d) => d.id)}
          panels={panelChoices(data.transferPanels, usedPanels(data), editing.target?.panel ?? null)}
          onSave={(device) => {
            const adding = editing.target === null;
            setEditing(null);
            save({ kind: adding ? 'addDevice' : 'editDevice', device });
          }}
          onCancel={() => setEditing(null)}
          blocked={saveBlocked(context, editing.target === null ? canAdd : canEdit)}
        />
      )}
    </>
  );
}

/** 入れるスロットの優先順位を、順位の順に文にする。 */
function ranksText(device: DeviceConfig): string {
  if (device.ranks.length === 0) {
    return '－';
  }
  return [...device.ranks]
    .sort((a, b) => a.rank - b.rank || a.stocker - b.stocker || a.slot - b.slot)
    .map((r) => labeled(String(r.rank), slotName(r.stocker, r.slot)))
    .join(listSeparator());
}

function DeviceDialog({
  target,
  existing,
  panels,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: DeviceConfig | null;
  readonly existing: readonly string[];
  readonly panels: readonly string[];
  readonly onSave: (device: DeviceToSave) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<DeviceDraft>(() => (target === null ? { id: '', panel: '', kind: '', slots: [''], places: '0', ranks: {} } : deviceDraftOf(target)));
  const problem = deviceProblem(draft, existing, target);
  const setSlot = (i: number, v: string) => setDraft((d) => ({ ...d, slots: d.slots.map((s, j) => (j === i ? v : s)) }));

  return (
    <FormDialog title={target === null ? say({ ja: '装置を加える', en: 'Add device' }) : say({ ja: `${target.id} を変える`, en: `Change ${target.id}` })} onCancel={onCancel}>
      {target === null && <TextField label={say({ ja: '装置のシリアルナンバー', en: 'Device serial number' })} value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label={say({ ja: '受け渡しパネル', en: 'Transfer panel' })} value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <TextField label={say({ ja: '装置の種類（空なら、シリアルナンバーの先頭の2文字）', en: 'Device type (if empty, the first two letters of the serial number)' })} value={draft.kind} onChange={(kind) => setDraft((d) => ({ ...d, kind }))} />
      <div className="flex flex-col gap-2">
        {draft.slots.map((s, i) => (
          <div key={i} className="flex items-end gap-2">
            <div className="flex-1">
              <TextField label={say({ ja: `ストッカー${i + 1} のスロットの数`, en: `Number of slots in stocker ${i + 1}` })} numeric value={s} onChange={(v) => setSlot(i, v)} />
            </div>
            <button
              type="button"
              aria-label={say({ ja: `ストッカー${i + 1} を外す`, en: `Remove stocker ${i + 1}` })}
              disabled={false}
              onClick={() => setDraft((d) => withoutStocker(d, i))}
              className={plainButton}
            >
              {say({ ja: '外す', en: 'Remove' })}
            </button>
          </div>
        ))}
      </div>
      <TextField label={say({ ja: 'プレートの置き場所の枚数', en: 'Number of plate places' })} numeric value={draft.places} onChange={(places) => setDraft((d) => ({ ...d, places }))} />
      <SlotRankFields draft={draft} onChange={(key, rank) => setDraft((d) => ({ ...d, ranks: { ...d.ranks, [key]: rank } }))} />
      <div className="flex flex-col gap-2">
        <div>
          <button type="button" onClick={() => setDraft((d) => ({ ...d, slots: [...d.slots, ''] }))} className={plainButton}>
            {say({ ja: 'ストッカーを加える', en: 'Add stocker' })}
          </button>
        </div>
      </div>
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: '装置を保存する', en: 'Save device' })} onCancel={onCancel} onSave={() => onSave({ id: draft.id.trim(), panel: draft.panel, slots: draft.slots.map(Number), slotRanks: draftSlotRanks(draft), platePlaces: Number(draft.places), kind: draft.kind.trim() })} />
    </FormDialog>
  );
}

/** スロットごとの、入れる優先順位の入力欄（空なら設定しない）。スロットの数が決まったストッカーだけ出す。 */
function SlotRankFields({ draft, onChange }: { readonly draft: DeviceDraft; readonly onChange: (key: string, rank: string) => void }) {
  const stockers = draft.slots.map((s, i) => ({ stocker: i + 1, count: isWholeNumber(s) ? Number(s) : 0 })).filter((s) => s.count > 0);
  if (stockers.length === 0) {
    return null;
  }
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="text-sm font-bold">{say({ ja: '入れるスロットの優先順位', en: 'Slot priority' })}</legend>
      <p className={note}>{say({ ja: '届けた消耗品は、順位の小さいスロットから入れます。空のスロットは、順位を入れたスロットのあとに、番号の順で使います。', en: 'Delivered consumables go into the slots with the smallest rank first. Slots without a rank are used after ranked ones, in number order.' })}</p>
      {stockers.map(({ stocker, count }) => (
        <div key={stocker} className="flex flex-wrap items-center gap-2">
          <span className="w-24 text-sm">{say({ ja: `ストッカー${stocker}`, en: `Stocker ${stocker}` })}</span>
          {Array.from({ length: count }, (_, j) => {
            const key = slotRankKey(stocker, j + 1);
            return (
              <label key={key} className="flex items-center gap-1 text-sm">
                {j + 1}
                <input
                  aria-label={say({ ja: `${slotName(stocker, j + 1)} の順位`, en: `Rank of ${slotName(stocker, j + 1)}` })}
                  type="number"
                  inputMode="numeric"
                  step={1}
                  min={1}
                  value={draft.ranks[key] ?? ''}
                  onChange={(e) => onChange(key, e.target.value)}
                  className={`${field} w-16 font-number text-[17px] font-semibold`}
                />
              </label>
            );
          })}
        </div>
      ))}
    </fieldset>
  );
}
