import { say, sayEach } from '../../../shared/i18n/language';
import { useState } from 'react';
import { nameOnlyProblem } from '../../tool/config';
import type { ConfigurationCommand } from '../../tool/api/configurationSnapshot';
import { FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { RowButtons, Table, useDeleteConfirm, saveBlocked, type TabProps, type ToolSettingsData } from '../../tool/settings/parts';

/** 名前だけを登録するもののタブの決まり（何の名前か、説明、並び、加える・消す操作）。 */
const NAMES = sayEach({
  workSize: {
    what: { ja: 'ワークのサイズ', en: 'workpiece size' },
    heading: { ja: 'ワークのサイズ', en: 'Workpiece size' },
    note: { ja: 'ワークのサイズは、名前だけを登録します。入庫のときに選びます。サイズで、使える装置やローダーは変わりません。', en: 'Workpiece sizes are registered by name only. They are chosen at receiving. The size does not affect which devices or loaders can be used.' },
    names: (data: ToolSettingsData) => data.workSizes,
    add: (name: string): ConfigurationCommand => ({ kind: 'addWorkSize', name }),
    remove: (name: string): ConfigurationCommand => ({ kind: 'deleteWorkSize', name }),
  },
  frameType: {
    what: { ja: 'フレームの種類', en: 'frame type' },
    heading: { ja: 'フレームの種類', en: 'Frame type' },
    note: { ja: 'フレームの種類は、名前だけを登録します。', en: 'Frame types are registered by name only.' },
    names: (data: ToolSettingsData) => data.frameTypes,
    add: (name: string): ConfigurationCommand => ({ kind: 'addFrameType', name }),
    remove: (name: string): ConfigurationCommand => ({ kind: 'deleteFrameType', name }),
  },
});

/** 名前だけを登録するもののタブ（ワークのサイズ、フレームの種類）。 */
export function NamesTab({ data, context, which }: TabProps & { readonly which: keyof typeof NAMES }) {
  const { what, heading, note, names: namesOf, add, remove: removeCommand } = NAMES[which];
  const names = namesOf(data);
  // 加える画面（開いたときのタブの版を覚え、保存するときに添える。null なら閉じている）
  const [adding, setAdding] = useState<{ readonly revision: string } | null>(null);
  const remove = useDeleteConfirm(context, (name) => (names.includes(name) ? null : 'gone'));
  const { canAdd } = context.actions;
  return (
    <>
      <Table note={note} addLabel={say({ ja: `${what}を加える`, en: `Add ${what}` })} allowed={canAdd && context.sendBlocked === null} onAdd={() => setAdding({ revision: context.revision })} columns={[heading]} notice={context.notice}>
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
  const problem = nameOnlyProblem(name, say({ ja: `${what}の名前`, en: `Name of the ${what}` }), existing);
  return (
    <FormDialog title={say({ ja: `${what}を加える`, en: `Add ${what}` })} onCancel={onCancel}>
      <TextField label={say({ ja: `${what}の名前`, en: `Name of the ${what}` })} value={name} onChange={setName} />
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: `${what}を保存する`, en: `Save ${what}` })} onCancel={onCancel} onSave={() => onSave(name.trim())} />
    </FormDialog>
  );
}
