import { say } from '../../../shared/i18n/language';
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
        note={say({ ja: 'ローダーは、ワークを入出庫する口です。入庫する形・出庫する形は、フレームに載っているか、そのままかです。出庫は、入庫したローダーへ戻します。', en: 'Loaders are where workpieces are received and shipped. The receiving and shipping shapes are either on a frame or bare. Workpieces are shipped back to the loader they were received at.' })}
        addLabel={say({ ja: 'ローダーを加える', en: 'Add loader' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={[say({ ja: 'ローダー', en: 'Loader' }), say({ ja: 'ローダーの種類', en: 'Loader type' }), say({ ja: '受け渡しパネル', en: 'Transfer panel' }), say({ ja: '入庫する形', en: 'Receiving shape' }), say({ ja: '出庫する形', en: 'Shipping shape' }), say({ ja: '置ける数', en: 'Capacity' })]}
        notice={context.notice}
      >
        {data.loaders.map((l) => (
          <tr key={l.id} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{l.id}</td>
            <td className={td}>{l.kind}</td>
            <td className={td}>{l.panel}</td>
            <td className={td}>{l.setting === null ? say({ ja: '設定がない', en: 'Not configured' }) : workFormName(l.setting.input)}</td>
            <td className={td}>{l.setting === null ? '－' : workFormName(l.setting.output)}</td>
            <td className={`${td} ${num}`}>{l.setting === null ? '－' : l.setting.capacity}</td>
            <td className="px-3 py-1.5">
              <RowButtons
                context={context}
                reason={null}
                onChange={() => setEditing({ target: l })}
                onDelete={() => remove.ask(say({ ja: 'ローダー', en: 'loader' }), l.id, { kind: 'deleteLoader', id: l.id })}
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
    <FormDialog title={target === null ? say({ ja: 'ローダーを加える', en: 'Add loader' }) : say({ ja: `${target.id} を変える`, en: `Change ${target.id}` })} onCancel={onCancel}>
      {target === null && <TextField label={say({ ja: 'ローダーのシリアルナンバー', en: 'Loader serial number' })} value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
      <Choice label={say({ ja: '受け渡しパネル', en: 'Transfer panel' })} value={draft.panel} options={panels} onChange={(panel) => setDraft((d) => ({ ...d, panel }))} />
      <TextField
        label={target === null ? say({ ja: 'ローダーの種類（空なら、シリアルナンバーの先頭の2文字）', en: 'Loader type (if empty, the first two letters of the serial number)' }) : say({ ja: 'ローダーの種類（空なら、今のまま）', en: 'Loader type (if empty, unchanged)' })}
        value={draft.kind}
        onChange={(kind) => setDraft((d) => ({ ...d, kind }))}
      />
      <Choice label={say({ ja: '入庫する形', en: 'Receiving shape' })} value={draft.input} options={WORK_FORMS} onChange={(input) => setDraft((d) => ({ ...d, input: input as WorkForm | '' }))} />
      <Choice label={say({ ja: '出庫する形', en: 'Shipping shape' })} value={draft.output} options={WORK_FORMS} onChange={(output) => setDraft((d) => ({ ...d, output: output as WorkForm | '' }))} />
      <TextField label={say({ ja: '置ける数', en: 'Capacity' })} value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel={say({ ja: 'ローダーを保存する', en: 'Save loader' })}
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
