import { say } from '../../../shared/i18n/language';
import { listSeparator } from '../../../shared/i18n/language';
import { useState } from 'react';
import {
  kindName,
  panelChoices,
  stationDeleteBlockedReason,
  stationProblem,
  STATION_SELECTIONS,
  type ConsumableKindConfig,
  type StationConfig,
  type StationDraft,
  type StationSelection,
} from '../config';
import { sortById } from '../../../shared/utils/listing';
import { Choice, FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { RowButtons, Table, useDeleteConfirm, useEditDialog, usedPanels, saveBlocked, type TabProps } from './parts';

/** ステーションのタブ（届ける元のステーションの選び方と、ステーション）。 */
export function StationTab({ data, context }: TabProps) {
  // 開いているダイアログ（null なら閉じている。target が null なら加える）
  // 変える相手は ID だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const [editing, setEditing, save] = useEditDialog(context, (id) => data.stations.find((x) => x.id === id), (x) => x.id);
  const remove = useDeleteConfirm(context, (id) => {
    const s = data.stations.find((x) => x.id === id);
    return s === undefined ? 'gone' : stationDeleteBlockedReason(s);
  });
  const { canAdd, canEdit } = context.actions;
  return (
    <>
      <div className="flex flex-col gap-1.5">
        <Choice
          label={say({ ja: '届ける元のステーションの選び方', en: 'How the source station is chosen' })}
          value={data.stationSelection}
          options={STATION_SELECTIONS}
          unselected={false}
          disabled={context.sendBlocked !== null || !context.permissions.has('stationSelection')}
          onChange={(rule) => context.operate({ kind: 'setStationSelection', rule: rule as StationSelection }, context.revision)}
        />
        <p className="m-0 text-[13px] text-ink-muted">{say({ ja: '同じ品種が複数のステーションにあるとき、どのステーションから届けるかを決めます。そのステーションが扱える消耗品の種類だけを候補にします。', en: 'Decides which station to deliver from when several have the same variety. Only consumable types a station handles are considered.' })}</p>
      </div>
      <Table
        note={say({ ja: 'ステーションの仕様が決まるまでは、スペースの数は扱いません。', en: 'The number of spaces is not managed until the station specification is decided.' })}
        addLabel={say({ ja: 'ステーションを加える', en: 'Add station' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={[say({ ja: 'ステーション', en: 'Station' }), say({ ja: '受け渡しパネル', en: 'Transfer panel' }), say({ ja: '扱える消耗品の種類', en: 'Consumable types handled' })]}
        notice={context.notice}
      >
        {sortById(data.stations).map((s) => (
            <tr key={s.id} className="border-b border-disabled-border">
              <td className={`${td} font-number text-[17px] font-bold`}>{s.id}</td>
              <td className={td}>{s.panel}</td>
              <td className={td}>{s.kinds.map((k) => kindName(k, data.kinds)).join(listSeparator())}</td>
              <td className="px-3 py-1.5">
                <RowButtons
                  context={context}
                  reason={stationDeleteBlockedReason(s)}
                  onChange={() => setEditing({ target: s })}
                  onDelete={() => remove.ask(say({ ja: 'ステーション', en: 'station' }), s.id, { kind: 'deleteStation', id: s.id })}
                />
              </td>
            </tr>
          ))}
      </Table>
      {remove.dialog}
      {editing !== null && (
        <StationDialog
          target={editing.target}
          existing={data.stations.map((s) => s.id)}
          panels={panelChoices(data.transferPanels, usedPanels(data), editing.target?.panel ?? null)}
          kinds={data.kinds}
          onSave={(station) => {
            const adding = editing.target === null;
            setEditing(null);
            save({ kind: adding ? 'addStation' : 'editStation', station });
          }}
          onCancel={() => setEditing(null)}
          blocked={saveBlocked(context, editing.target === null ? canAdd : canEdit)}
        />
      )}
    </>
  );
}

function StationDialog({
  target,
  existing,
  panels,
  kinds,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: StationConfig | null;
  readonly existing: readonly string[];
  readonly panels: readonly string[];
  /** 消耗品の種類（扱える種類の選択肢）。 */
  readonly kinds: readonly ConsumableKindConfig[];
  readonly onSave: (station: StationDraft) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<StationDraft>({ id: target?.id ?? '', panel: target?.panel ?? '', kinds: target?.kinds ?? [] });
  const problem = stationProblem(draft, existing, target, kinds);
  const toggle = (id: string, on: boolean) =>
    setDraft((d) => ({ ...d, kinds: kinds.map((k) => k.id).filter((k) => (k === id ? on : d.kinds.includes(k))) }));
  return (
    <FormDialog title={target === null ? say({ ja: 'ステーションを加える', en: 'Add station' }) : say({ ja: `${target.id} を変える`, en: `Change ${target.id}` })} onCancel={onCancel}>
      {target === null && <TextField label={say({ ja: 'ステーションのシリアルナンバー', en: 'Station serial number' })} value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label={say({ ja: '受け渡しパネル', en: 'Transfer panel' })} value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <fieldset className="m-0 flex flex-col gap-1.5 border-0 p-0">
        <legend className="mb-1.5 text-sm font-bold">{say({ ja: '扱える消耗品の種類', en: 'Consumable types handled' })}</legend>
        {kinds.map((k) => (
          <label key={k.id} className="flex min-h-11 items-center gap-2 text-[15px]">
            <input type="checkbox" className="size-5" checked={draft.kinds.includes(k.id)} onChange={(e) => toggle(k.id, e.target.checked)} />
            {k.name}
          </label>
        ))}
      </fieldset>
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: 'ステーションを保存する', en: 'Save station' })} onCancel={onCancel} onSave={() => onSave({ id: draft.id.trim(), panel: draft.panel, kinds: draft.kinds })} />
    </FormDialog>
  );
}
