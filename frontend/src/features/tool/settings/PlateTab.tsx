import { say } from '../../../shared/i18n/language';
import { listSeparator } from '../../../shared/i18n/language';
import { useState } from 'react';
import { kindName, plateTypeDeleteBlockedReason, plateTypeProblem, type PlateTypeConfig } from '../config';
import { FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { CarrierField, num, RowButtons, Table, useDeleteConfirm, useEditDialog, saveBlocked, type TabProps } from './parts';

/** プレートの種類のタブ（プレートを運ぶキャリアの種類と、プレートの種類）。 */
export function PlateTab({ data, context }: TabProps) {
  // 開いているダイアログ（null なら閉じている。target が null なら加える）
  // 変える相手は ID だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const [editing, setEditing, save] = useEditDialog(context, (id) => data.plateTypes.find((x) => x.id === id), (x) => x.id);
  const remove = useDeleteConfirm(context, (id) => {
    const p = data.plateTypes.find((x) => x.id === id);
    return p === undefined ? 'gone' : plateTypeDeleteBlockedReason(p, data.kinds);
  });
  const { canAdd, canEdit } = context.actions;
  return (
    <>
      <CarrierField
        label={say({ ja: 'プレートを運ぶキャリアの種類', en: 'Carrier type for plates' })}
        missing={say({ ja: 'まだ決めていないので、プレートの搬送を頼めません。', en: 'It has not been chosen yet, so plate transports cannot be requested.' })}
        current={data.plateCarrier}
        disabled={context.sendBlocked !== null || !canEdit}
        onSave={(carrier) => context.operate({ kind: 'setPlateCarrier', carrier }, context.revision)}
      />
      <Table
        note={say({ ja: '1枚のプレートに載る個数は、プレートの種類で決まります（どの品種でも同じ）。兼用 AGV のキャリアには、プレートが1枚入ります。', en: 'The plate type determines how many items fit on one plate (the same for every variety). The carrier of a shared AGV holds one plate.' })}
        addLabel={say({ ja: 'プレートの種類を加える', en: 'Add plate type' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={[say({ ja: 'プレートの種類', en: 'Plate type' }), say({ ja: '使う消耗品の種類', en: 'Consumable types using it' }), say({ ja: '1枚に載る個数', en: 'Count per plate' }), say({ ja: 'ステーションの空のプレート', en: 'Empty plates at stations' })]}
        notice={context.notice}
      >
        {data.plateTypes.map((p) => (
          <tr key={p.id} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{p.id}</td>
            <td className={td}>{p.usedBy.map((k) => kindName(k, data.kinds)).join(listSeparator()) || say({ ja: 'なし', en: 'None' })}</td>
            <td className={`${td} ${num}`}>{p.capacity}</td>
            <td className={td}>{p.emptyPlates.map((e) => say({ ja: `${e.station}：${e.count}枚`, en: `${e.station}: ${e.count}` })).join(listSeparator()) || '－'}</td>
            <td className="px-3 py-1.5">
              <RowButtons
                context={context}
                reason={plateTypeDeleteBlockedReason(p, data.kinds)}
                onChange={() => setEditing({ target: p })}
                onDelete={() => remove.ask(say({ ja: 'プレートの種類', en: 'plate type' }), p.id, { kind: 'deletePlateType', id: p.id })}
              />
            </td>
          </tr>
        ))}
      </Table>
      {remove.dialog}
      {editing !== null && (
        <PlateTypeDialog
          target={editing.target}
          existing={data.plateTypes.map((p) => p.id)}
          onSave={(plate) => {
            const adding = editing.target === null;
            setEditing(null);
            save({ kind: adding ? 'addPlateType' : 'editPlateType', ...plate });
          }}
          onCancel={() => setEditing(null)}
          blocked={saveBlocked(context, editing.target === null ? canAdd : canEdit)}
        />
      )}
    </>
  );
}

function PlateTypeDialog({
  target,
  existing,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: PlateTypeConfig | null;
  readonly existing: readonly string[];
  readonly onSave: (plate: { readonly id: string; readonly capacity: number }) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState({ id: target?.id ?? '', capacity: target === null ? '' : String(target.capacity) });
  const problem = plateTypeProblem(draft, existing, target);
  return (
    <FormDialog title={target === null ? say({ ja: 'プレートの種類を加える', en: 'Add plate type' }) : say({ ja: `${target.id} を変える`, en: `Change ${target.id}` })} onCancel={onCancel}>
      {target === null && <TextField label={say({ ja: 'プレートの種類の名前', en: 'Plate type name' })} value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <TextField label={say({ ja: '1枚に載る個数', en: 'Count per plate' })} numeric value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: 'プレートの種類を保存する', en: 'Save plate type' })} onCancel={onCancel} onSave={() => onSave({ id: draft.id.trim(), capacity: Number(draft.capacity) })} />
    </FormDialog>
  );
}
