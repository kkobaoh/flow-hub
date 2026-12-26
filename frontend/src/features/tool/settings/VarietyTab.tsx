import { say } from '../../../shared/i18n/language';
import { useState, type ReactNode } from 'react';
import { idProblem, kindName, removeIdBlockedReason, varietyDeleteBlockedReason, varietyKindChoices, varietyProblem, type Variety } from '../config';
import { byIdNumber } from '../../../shared/utils/listing';
import { Choice, darkButton, FormDialog, FormFooter, note, plainButton, td, TextField } from '../../../shared/components/forms';
import { DialogBlocked } from '../../../shared/components/DialogFrame';
import { num, RowButtons, Table, useDeleteConfirm, useEditDialog, saveBlocked, type TabProps } from './parts';

/** 消耗品の閲覧の権限がなくて、在庫にある ID をサーバーが隠したときに出す文（ないとはしない）。 */
const HIDDEN_STOCK = { ja: '在庫にある ID（閲覧の権限がありません）', en: 'IDs in stock (no permission to view)' };

/** 品種のタブ（品種と、ID と品種の対応）。 */
export function VarietyTab({ data, context }: TabProps) {
  // 品種を加える・変える画面と、ID の対応の画面。品種は名前だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const find = (name: string) => data.varieties.find((x) => x.name === name);
  const [editing, setEditing, save] = useEditDialog(context, find, (v) => v.name);
  const [ids, setIds] = useEditDialog(context, find, (v) => v.name);
  const remove = useDeleteConfirm(context, (name) => {
    const v = find(name);
    return v === undefined ? 'gone' : varietyDeleteBlockedReason(v);
  });
  const { canAdd, canEdit } = context.actions;
  const canAddId = context.permissions.has('arrivalAdd');
  const canRemoveId = context.permissions.has('arrivalRemove');
  const close = () => {
    setEditing(null);
    setIds(null);
  };
  return (
    <>
      <Table
        note={say({ ja: '品種の間に互換性はありません。ステーションで読んだ ID をどの品種にするか（ID と品種の対応）を、前もって登録しておきます。', en: 'Varieties are not interchangeable. Register in advance which variety each ID read at a station belongs to.' })}
        addLabel={say({ ja: '品種を加える', en: 'Add variety' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={[say({ ja: '品種', en: 'Variety' }), say({ ja: '消耗品の種類', en: 'Consumable type' }), say({ ja: '対応させた ID', en: 'Assigned IDs' })]}
        notice={context.notice}
      >
        {[...data.varieties]
          .sort((a, b) => byIdNumber(a.name, b.name))
          .map((v) => (
            <tr key={v.name} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{v.name}</td>
              <td className={td}>{kindName(v.kind, data.kinds)}</td>
              <td className={`${td} ${num}`}>{v.stockedHidden ? `${v.ids.length} ＋ ${say(HIDDEN_STOCK)}` : v.ids.length}</td>
              <td className="px-3 py-1.5">
                <RowButtons
                  context={context}
                  reason={varietyDeleteBlockedReason(v)}
                  onChange={() => setEditing({ target: v })}
                  onDelete={() => remove.ask(say({ ja: '品種', en: 'variety' }), v.name, { kind: 'deleteVariety', name: v.name })}
                  extra={
                    <button
                      type="button"
                      disabled={context.sendBlocked !== null || !(canAddId || canRemoveId)}
                      onClick={() => setIds({ target: v })}
                      className={plainButton}
                    >
                      {say({ ja: 'ID の対応', en: 'Assign IDs' })}
                    </button>
                  }
                />
              </td>
            </tr>
          ))}
      </Table>
      {remove.dialog}
      {editing !== null && (
        <VarietyDialog
          target={editing.target}
          existing={data.varieties.map((v) => v.name)}
          kinds={varietyKindChoices(data.kinds)}
          onSave={(v) => {
            const adding = editing.target === null;
            close();
            save({ kind: adding ? 'addVariety' : 'editVariety', name: v.name, consumableKind: v.kind });
          }}
          onCancel={close}
          blocked={saveBlocked(context, editing.target === null ? canAdd : canEdit)}
        />
      )}
      {ids?.target != null && (
        <IdsDialog
          variety={ids.target.name}
          varieties={data.varieties}
          canAdd={context.sendBlocked === null && canAddId}
          canRemove={context.sendBlocked === null && canRemoveId}
          blocked={context.sendBlocked}
          notice={context.notice}
          // ID の対応は、画面を開いたまま1つずつ保存するので、その場で決める操作と同じく、押したときに出ている版を添える
          onAdd={(variety, id) => context.operate({ kind: 'addId', variety, id }, context.revision)}
          onRemove={(id) => context.operate({ kind: 'removeId', id }, context.revision)}
          onClose={close}
        />
      )}
    </>
  );
}

function VarietyDialog({
  target,
  existing,
  kinds,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: Variety | null;
  readonly existing: readonly string[];
  /** 選べる消耗品の種類（ID と名前）。 */
  readonly kinds: readonly (readonly [string, string])[];
  readonly onSave: (variety: { readonly name: string; readonly kind: string }) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState({ name: target?.name ?? '', kind: target?.kind ?? '' });
  const problem = varietyProblem(draft, existing, target);
  return (
    <FormDialog title={target === null ? say({ ja: '品種を加える', en: 'Add variety' }) : say({ ja: `${target.name} を変える`, en: `Change ${target.name}` })} onCancel={onCancel}>
      {target === null && <TextField label={say({ ja: '品種の名前', en: 'Variety name' })} value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />}
      <Choice label={say({ ja: '消耗品の種類', en: 'Consumable type' })} value={draft.kind} options={kinds} onChange={(kind) => setDraft((d) => ({ ...d, kind }))} />
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel={say({ ja: '品種を保存する', en: 'Save variety' })}
        onCancel={onCancel}
        onSave={() => onSave({ name: draft.name.trim(), kind: draft.kind })}
      />
    </FormDialog>
  );
}

function IdsDialog({
  variety: name,
  varieties,
  canAdd,
  canRemove,
  blocked,
  notice,
  onAdd,
  onRemove,
  onClose,
}: {
  readonly variety: string;
  readonly varieties: readonly Variety[];
  readonly canAdd: boolean;
  readonly canRemove: boolean;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
  /** 断られた理由。 */
  readonly notice: ReactNode;
  readonly onAdd: (variety: string, id: string) => void;
  /** ID の対応を外す（ID はどれか1つの品種にしか対応しないので、ID だけを送る）。 */
  readonly onRemove: (id: string) => void;
  readonly onClose: () => void;
}) {
  const [id, setId] = useState('');
  const variety = varieties.find((v) => v.name === name);
  if (variety === undefined) {
    return null;
  }
  const problem = id.trim() === '' ? null : idProblem(id, varieties);
  return (
    <FormDialog title={say({ ja: `${name} の ID の対応`, en: `IDs assigned to ${name}` })} onCancel={onClose}>
      <p className={note}>{say({ ja: `ステーションで読んだ ID が、ここにあれば、${name} の新品として入庫します。在庫にある ID は外せません。`, en: `If an ID read at a station is listed here, the item is received as a new ${name}. IDs in stock cannot be removed.` })}</p>
      <div className="flex items-end gap-2">
        <div className="flex-1">
          <TextField label={say({ ja: '加える ID', en: 'ID to add' })} value={id} onChange={setId} />
        </div>
        <button
          type="button"
          disabled={!canAdd || id.trim() === '' || problem !== null}
          onClick={() => {
            onAdd(name, id.trim());
            setId('');
          }}
          className={darkButton}
        >
          {say({ ja: '加える', en: 'Add' })}
        </button>
      </div>
      {problem !== null && <p className="m-0 text-sm text-ink-muted">{problem}</p>}
      <DialogBlocked reason={blocked} />
      {notice}
      {variety.stockedHidden && <p className="m-0 text-[15px] text-ink-muted">{say(HIDDEN_STOCK)}</p>}
      {variety.ids.length === 0 ? (
        variety.stockedHidden ? null : <p className="m-0 text-[15px] text-ink-muted">{say({ ja: 'まだ ID を対応させていません。', en: 'No IDs are assigned yet.' })}</p>
      ) : (
        <ul className="m-0 flex max-h-72 list-none flex-col overflow-y-auto p-0">
          {[...variety.ids].sort(byIdNumber).map((i) => {
            const reason = removeIdBlockedReason(variety, i);
            return (
              <li key={i} className="flex flex-wrap items-center justify-between gap-2 border-b border-disabled-border py-1.5">
                <span className="font-number text-[17px] font-semibold">{i}</span>
                <span className="flex items-center gap-2">
                  {reason !== null && <span className={note}>{say({ ja: '在庫にある', en: 'In stock' })}</span>}
                  <button type="button" disabled={!canRemove || reason !== null} title={reason ?? undefined} onClick={() => onRemove(i)} className={plainButton}>
                    {say({ ja: '外す', en: 'Remove' })}
                  </button>
                </span>
              </li>
            );
          })}
        </ul>
      )}
      <div className="flex justify-end">
        <button type="button" onClick={onClose} className={plainButton}>
          {say({ ja: '閉じる', en: 'Close' })}
        </button>
      </div>
    </FormDialog>
  );
}
