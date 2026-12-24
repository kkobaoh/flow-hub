import { useState } from 'react';
import { panelChoices } from '../../tool/config';
import { loaderProblem, WORK_FORMS, workFormName, type LoaderConfig, type LoaderDraft, type LoaderToSave, type WorkForm } from '../workConfig';
import { Choice, FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { num, RowButtons, Table, useDeleteConfirm, useEditDialog, usedPanels, saveBlocked, type TabProps } from '../../tool/settings/parts';

/** ローダーのタブ（ワークを入出庫する口）。 */
export function LoaderTab({ data, context }: TabProps) {
  // 開いているダイアログ（null なら閉じている。target が null なら加える）
  // 変える相手は ID だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const [editing, setEditing, save] = useEditDialog(context, (id) => data.loaders.find((x) => x.id === id), (x) => x.id);
  const remove = useDeleteConfirm(context, (id) => (data.loaders.some((l) => l.id === id) ? null : 'gone'));
  const { canAdd, canEdit } = context.actions;
  return (
    <>
      <Table
        note="ローダーは、ワークを入出庫する口です。入庫する形・出庫する形は、フレームに載っているか、そのままかです。出庫は、入庫したローダーへ戻します。"
        addLabel="ローダーを加える"
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={['ローダー', 'ローダーの種類', '受け渡しパネル', '入庫する形', '出庫する形', '置ける数']}
        notice={context.notice}
      >
        {data.loaders.map((l) => (
          <tr key={l.id} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{l.id}</td>
            <td className={td}>{l.kind}</td>
            <td className={td}>{l.panel}</td>
            <td className={td}>{l.setting === null ? '設定がない' : workFormName(l.setting.input)}</td>
            <td className={td}>{l.setting === null ? '－' : workFormName(l.setting.output)}</td>
            <td className={`${td} ${num}`}>{l.setting === null ? '－' : l.setting.capacity}</td>
            <td className="px-3 py-1.5">
              <RowButtons
                context={context}
                reason={null}
                onChange={() => setEditing({ target: l })}
                onDelete={() => remove.ask('ローダー', l.id, { kind: 'deleteLoader', id: l.id })}
              />
            </td>
          </tr>
        ))}
      </Table>
      {remove.dialog}
      {editing !== null && (
        <LoaderDialog
          target={editing.target}
          existing={data.loaders.map((l) => l.id)}
          panels={panelChoices(data.transferPanels, usedPanels(data), editing.target?.panel ?? null)}
          onSave={(loader) => {
            const adding = editing.target === null;
            setEditing(null);
            save({ kind: adding ? 'addLoader' : 'editLoader', loader });
          }}
          onCancel={() => setEditing(null)}
          blocked={saveBlocked(context, editing.target === null ? canAdd : canEdit)}
        />
      )}
    </>
  );
}

/** ローダーを加える・変える。形は既定の値を置かず、必ず選ぶ。置ける数は 1 から始める。シリアルナンバーは変えられない。 */
function LoaderDialog({
  target,
  existing,
  panels,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: LoaderConfig | null;
  readonly existing: readonly string[];
  readonly panels: readonly string[];
  readonly onSave: (loader: LoaderToSave) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<LoaderDraft>(() =>
    target === null
      ? { id: '', panel: '', kind: '', input: '', output: '', capacity: '1' }
      : {
          id: target.id,
          panel: target.panel,
          kind: target.kind,
          input: target.setting?.input ?? '',
          output: target.setting?.output ?? '',
          capacity: String(target.setting?.capacity ?? 1),
        },
  );
  const problem = loaderProblem(draft, existing, target === null);
  return (
    <FormDialog title={target === null ? 'ローダーを加える' : `${target.id} を変える`} onCancel={onCancel}>
      {target === null && <TextField label="ローダーのシリアルナンバー" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label="受け渡しパネル" value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <TextField
        label={target === null ? 'ローダーの種類（空なら、シリアルナンバーの先頭の2文字）' : 'ローダーの種類（空なら、今のまま）'}
        value={draft.kind}
        onChange={(kind) => setDraft((d) => ({ ...d, kind }))}
      />
      <Choice label="入庫する形" value={draft.input} options={WORK_FORMS} onChange={(input) => setDraft((d) => ({ ...d, input: input as WorkForm | '' }))} />
      <Choice label="出庫する形" value={draft.output} options={WORK_FORMS} onChange={(output) => setDraft((d) => ({ ...d, output: output as WorkForm | '' }))} />
      <TextField label="置ける数" value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel="ローダーを保存する"
        onCancel={onCancel}
        onSave={() => {
          if (draft.input !== '' && draft.output !== '') {
            onSave({ id: draft.id.trim(), panel: draft.panel, kind: draft.kind.trim(), input: draft.input, output: draft.output, capacity: Number(draft.capacity.trim()) });
          }
        }}
      />
    </FormDialog>
  );
}
