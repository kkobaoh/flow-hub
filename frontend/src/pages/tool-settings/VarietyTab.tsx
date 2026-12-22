import { useState, type ReactNode } from 'react';
import { idProblem, kindName, removeIdBlockedReason, varietyDeleteBlockedReason, varietyKindChoices, varietyProblem, type Variety } from '../../features/tool/config';
import { byIdNumber } from '../../shared/utils/listing';
import { Choice, darkButton, FormDialog, FormFooter, note, plainButton, td, TextField } from '../../shared/components/forms';
import { num, RowButtons, Table, useDeleteConfirm, useEditDialog, type TabProps } from './parts';

/** 消耗品の閲覧の権限がなくて、在庫にある ID をサーバーが隠したときに出す文（ないとはしない）。 */
const HIDDEN_STOCK = '在庫にある ID（閲覧の権限がありません）';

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
        note="品種の間に互換性はありません。ステーションで読んだ ID をどの品種にするか（ID と品種の対応）を、前もって登録しておきます。"
        addLabel="品種を加える"
        allowed={canAdd && context.serverEnabled}
        onAdd={() => setEditing({ target: null })}
        columns={['品種', '消耗品の種類', '対応させた ID']}
        notice={context.notice}
      >
        {[...data.varieties]
          .sort((a, b) => byIdNumber(a.name, b.name))
          .map((v) => (
            <tr key={v.name} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{v.name}</td>
              <td className={td}>{kindName(v.kind, data.kinds)}</td>
              <td className={`${td} ${num}`}>{v.stockedHidden ? `${v.ids.length} ＋ ${HIDDEN_STOCK}` : v.ids.length}</td>
              <td className="px-3 py-1.5">
                <RowButtons
                  context={context}
                  reason={varietyDeleteBlockedReason(v)}
                  onChange={() => setEditing({ target: v })}
                  onDelete={() => remove.ask('品種', v.name, { kind: 'deleteVariety', name: v.name })}
                  extra={
                    <button
                      type="button"
                      disabled={!context.serverEnabled || !(canAddId || canRemoveId)}
                      onClick={() => setIds({ target: v })}
                      className={plainButton}
                    >
                      ID の対応
                    </button>
                  }
                />
              </td>
            </tr>
          ))}
      </Table>
      {remove.dialog}
      {editing !== null && context.serverEnabled && (editing.target === null ? canAdd : canEdit) && (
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
        />
      )}
      {ids?.target != null && (
        <IdsDialog
          variety={ids.target.name}
          varieties={data.varieties}
          canAdd={context.serverEnabled && canAddId}
          canRemove={context.serverEnabled && canRemoveId}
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
}: {
  readonly target: Variety | null;
  readonly existing: readonly string[];
  /** 選べる消耗品の種類（ID と名前）。 */
  readonly kinds: readonly (readonly [string, string])[];
  readonly onSave: (variety: { readonly name: string; readonly kind: string }) => void;
  readonly onCancel: () => void;
}) {
  const [draft, setDraft] = useState({ name: target?.name ?? '', kind: target?.kind ?? '' });
  const problem = varietyProblem(draft, existing, target);
  return (
    <FormDialog title={target === null ? '品種を加える' : `${target.name} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="品種の名前" value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />}
      <Choice label="消耗品の種類" value={draft.kind} options={kinds} onChange={(kind) => setDraft((d) => ({ ...d, kind }))} />
      <FormFooter
        problem={problem}
        saveLabel="品種を保存する"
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
  notice,
  onAdd,
  onRemove,
  onClose,
}: {
  readonly variety: string;
  readonly varieties: readonly Variety[];
  readonly canAdd: boolean;
  readonly canRemove: boolean;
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
    <FormDialog title={`${name} の ID の対応`} onCancel={onClose}>
      <p className={note}>ステーションで読んだ ID が、ここにあれば、{name} の新品として入庫します。在庫にある ID は外せません。</p>
      <div className="flex items-end gap-2">
        <div className="flex-1">
          <TextField label="加える ID" value={id} onChange={setId} />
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
          加える
        </button>
      </div>
      {problem !== null && <p className="m-0 text-sm text-ink-muted">{problem}</p>}
      {notice}
      {variety.stockedHidden && <p className="m-0 text-[15px] text-ink-muted">{HIDDEN_STOCK}</p>}
      {variety.ids.length === 0 ? (
        variety.stockedHidden ? null : <p className="m-0 text-[15px] text-ink-muted">まだ ID を対応させていません。</p>
      ) : (
        <ul className="m-0 flex max-h-72 list-none flex-col overflow-y-auto p-0">
          {[...variety.ids].sort(byIdNumber).map((i) => {
            const reason = removeIdBlockedReason(variety, i);
            return (
              <li key={i} className="flex flex-wrap items-center justify-between gap-2 border-b border-disabled-border py-1.5">
                <span className="font-number text-[17px] font-semibold">{i}</span>
                <span className="flex items-center gap-2">
                  {reason !== null && <span className={note}>在庫にある</span>}
                  <button type="button" disabled={!canRemove || reason !== null} title={reason ?? undefined} onClick={() => onRemove(i)} className={plainButton}>
                    外す
                  </button>
                </span>
              </li>
            );
          })}
        </ul>
      )}
      <div className="flex justify-end">
        <button type="button" onClick={onClose} className={plainButton}>
          閉じる
        </button>
      </div>
    </FormDialog>
  );
}
