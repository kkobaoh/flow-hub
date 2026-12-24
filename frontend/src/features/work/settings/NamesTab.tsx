import { useState } from 'react';
import { nameOnlyProblem } from '../../tool/config';
import type { ConfigurationCommand } from '../../tool/api/configurationSnapshot';
import { FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { RowButtons, Table, useDeleteConfirm, saveBlocked, type TabProps, type ToolSettingsData } from '../../tool/settings/parts';

/** 名前だけを登録するもののタブの決まり（何の名前か、説明、並び、加える・消す操作）。 */
const NAMES = {
  workSize: {
    what: 'ワークのサイズ',
    note: 'ワークのサイズは、名前だけを登録します。入庫のときに選びます。サイズで、使える装置やローダーは変わりません。',
    names: (data: ToolSettingsData) => data.workSizes,
    add: (name: string): ConfigurationCommand => ({ kind: 'addWorkSize', name }),
    remove: (name: string): ConfigurationCommand => ({ kind: 'deleteWorkSize', name }),
  },
  frameType: {
    what: 'フレームの種類',
    note: 'フレームの種類は、名前だけを登録します。',
    names: (data: ToolSettingsData) => data.frameTypes,
    add: (name: string): ConfigurationCommand => ({ kind: 'addFrameType', name }),
    remove: (name: string): ConfigurationCommand => ({ kind: 'deleteFrameType', name }),
  },
} as const;

/** 名前だけを登録するもののタブ（ワークのサイズ、フレームの種類）。 */
export function NamesTab({ data, context, which }: TabProps & { readonly which: keyof typeof NAMES }) {
  const { what, note, names: namesOf, add, remove: removeCommand } = NAMES[which];
  const names = namesOf(data);
  // 加える画面（開いたときのタブの版を覚え、保存するときに添える。null なら閉じている）
  const [adding, setAdding] = useState<{ readonly revision: string } | null>(null);
  const remove = useDeleteConfirm(context, (name) => (names.includes(name) ? null : 'gone'));
  const { canAdd } = context.actions;
  return (
    <>
      <Table note={note} addLabel={`${what}を加える`} allowed={canAdd && context.sendBlocked === null} onAdd={() => setAdding({ revision: context.revision })} columns={[what]} notice={context.notice}>
        {names.map((name) => (
          <tr key={name} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{name}</td>
            <td className="px-3 py-1.5">
              <RowButtons context={context} reason={null} onChange={null} onDelete={() => remove.ask(what, name, removeCommand(name))} />
            </td>
          </tr>
        ))}
      </Table>
      {remove.dialog}
      {adding !== null && (
        <NameDialog
          what={what}
          existing={names}
          onSave={(name) => {
            setAdding(null);
            context.operate(add(name), adding.revision);
          }}
          onCancel={() => setAdding(null)}
          blocked={saveBlocked(context, canAdd)}
        />
      )}
    </>
  );
}

/** 名前だけを登録するものを加える（ワークのサイズ、フレームの種類）。 */
function NameDialog({
  what,
  existing,
  onSave,
  onCancel,
  blocked,
}: {
  readonly what: string;
  readonly existing: readonly string[];
  readonly onSave: (name: string) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [name, setName] = useState('');
  const problem = nameOnlyProblem(name, `${what}の名前`, existing);
  return (
    <FormDialog title={`${what}を加える`} onCancel={onCancel}>
      <TextField label={`${what}の名前`} value={name} onChange={setName} />
      <FormFooter blocked={blocked} problem={problem} saveLabel={`${what}を保存する`} onCancel={onCancel} onSave={() => onSave(name.trim())} />
    </FormDialog>
  );
}
