import { say } from '../../../shared/i18n/language';
import { listSeparator } from '../../../shared/i18n/language';
import { useState } from 'react';
import { processKindDeleteBlockedReason, processKindProblem } from '../config';
import { FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { RowButtons, Table, useDeleteConfirm, saveBlocked, type TabProps } from './parts';

/** 加工の種類のタブ（名前だけを登録する。変えられない）。 */
export function ProcessTab({ data, context }: TabProps) {
  // 加える画面（開いたときのタブの版を覚え、保存するときに添える。null なら閉じている）
  const [adding, setAdding] = useState<{ readonly revision: string } | null>(null);
  const remove = useDeleteConfirm(context, (name) =>
    data.processKinds.some((k) => k.name === name) ? processKindDeleteBlockedReason(name, data.kinds) : 'gone',
  );
  const { canAdd } = context.actions;
  return (
    <>
      <Table
        note={say({ ja: '加工の種類は、名前だけを登録します。どの消耗品の種類（ダイシングブレード、プリカットボード、グラインダーホイール）をどの加工の種類に入れるかは、消耗品の種類の設定で決めます。', en: 'Processing types are registered by name only. Which consumable types (dicing blade, precut board, grinder wheel) belong to which processing type is set under consumable types.' })}
        addLabel={say({ ja: '加工の種類を加える', en: 'Add processing type' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setAdding({ revision: context.revision })}
        columns={[say({ ja: '加工の種類', en: 'Processing type' }), say({ ja: '入れている消耗品の種類', en: 'Consumable types included' })]}
        notice={context.notice}
      >
        {data.processKinds.map((k) => (
          <tr key={k.name} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{k.name}</td>
            <td className={td}>{data.kinds.filter((c) => c.setup?.processKind === k.name).map((c) => c.name).join(listSeparator()) || say({ ja: 'なし', en: 'None' })}</td>
            <td className="px-3 py-1.5">
              <RowButtons
                context={context}
                reason={processKindDeleteBlockedReason(k.name, data.kinds)}
                onChange={null}
                onDelete={() => remove.ask(say({ ja: '加工の種類', en: 'processing type' }), k.name, { kind: 'deleteProcessKind', name: k.name })}
              />
            </td>
          </tr>
        ))}
      </Table>
      {remove.dialog}
      {adding !== null && (
        <ProcessKindDialog
          existing={data.processKinds.map((k) => k.name)}
          onSave={(name) => {
            setAdding(null);
            context.operate({ kind: 'addProcessKind', name }, adding.revision);
          }}
          onCancel={() => setAdding(null)}
          blocked={saveBlocked(context, canAdd)}
        />
      )}
    </>
  );
}

function ProcessKindDialog({
  existing,
  onSave,
  onCancel,
  blocked,
}: {
  readonly existing: readonly string[];
  readonly onSave: (name: string) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [name, setName] = useState('');
  const problem = processKindProblem(name, existing);
  return (
    <FormDialog title={say({ ja: '加工の種類を加える', en: 'Add processing type' })} onCancel={onCancel}>
      <TextField label={say({ ja: '加工の種類の名前', en: 'Processing type name' })} value={name} onChange={setName} />
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: '加工の種類を保存する', en: 'Save processing type' })} onCancel={onCancel} onSave={() => onSave(name.trim())} />
    </FormDialog>
  );
}
