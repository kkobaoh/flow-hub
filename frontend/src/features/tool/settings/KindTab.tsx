import { say } from '../../../shared/i18n/language';
import { useState } from 'react';
import { kindDraftOf, kindProblem, kindSetupOf, type ConsumableKindConfig, type KindDraft, type KindSetup } from '../config';
import { Choice, FormDialog, FormFooter, td, TextField } from '../../../shared/components/forms';
import { num, RowButtons, Table, useEditDialog, saveBlocked, type TabProps } from './parts';

/** 消耗品の種類のタブ（種類はサーバーのコードで決まる。加工の種類と運び方の設定を決める・変える）。 */
export function KindTab({ data, context }: TabProps) {
  // 変える種類は ID だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const [open, setOpen, save] = useEditDialog(context, (id) => data.kinds.find((k) => k.id === id), (k) => k.id, (k) => k.name);
  const editing = open?.target ?? null;
  return (
    <>
      <Table
        note={say({ ja: '運び方は、消耗品の種類で決まります（設定では変えません）。プレート搬送はプレートの種類を、専用 AGV 搬送はキャリアの種類とキャリアに入る個数を決めます。決めていない消耗品の種類は使いません（品種を加えられません）。', en: 'How a consumable is carried depends on its type (it cannot be changed here). Set the plate type for plate transport, and the carrier type and count per carrier for dedicated AGV transport. Consumable types that are not set up are not used (varieties cannot be added).' })}
        addLabel={null}
        allowed={false}
        onAdd={() => undefined}
        columns={[say({ ja: '消耗品の種類', en: 'Consumable type' }), say({ ja: '加工の種類', en: 'Processing type' }), say({ ja: '運び方', en: 'Carried by' }), say({ ja: 'プレートの種類', en: 'Plate type' }), say({ ja: 'キャリアの種類', en: 'Carrier type' }), say({ ja: 'キャリアに入る個数', en: 'Count per carrier' })]}
        notice={context.notice}
      >
        {data.kinds.map((k) => (
          <tr key={k.id} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{k.name}</td>
            <td className={td}>{k.setup?.processKind ?? say({ ja: 'まだ決めていない', en: 'Not set yet' })}</td>
            <td className={td}>{k.carriage === 'plate' ? say({ ja: 'プレート搬送', en: 'Plate transport' }) : say({ ja: '専用 AGV 搬送', en: 'Dedicated AGV transport' })}</td>
            <td className={td}>{k.setup?.carriage === 'plate' ? k.setup.plate : '－'}</td>
            <td className={td}>{k.setup?.carriage === 'carrier' ? k.setup.carrier : '－'}</td>
            <td className={`${td} ${num}`}>{k.setup?.carriage === 'carrier' ? k.setup.capacity : '－'}</td>
            <td className="px-3 py-1.5">
              <RowButtons context={context} reason={null} onChange={() => setOpen({ target: k })} onDelete={null} changeLabel={k.setup === null ? say({ ja: '決める', en: 'Set up' }) : say({ ja: '変える', en: 'Change' })} />
            </td>
          </tr>
        ))}
      </Table>
      {editing !== null && (
        <KindDialog
          kind={editing}
          processKinds={data.processKinds.map((p) => p.name)}
          plateTypes={data.plateTypes.map((p) => p.id)}
          onSave={(setup) => {
            const consumableKind = editing.id;
            setOpen(null);
            save({ kind: 'editKind', consumableKind, setup });
          }}
          onCancel={() => setOpen(null)}
          blocked={saveBlocked(context, context.actions.canEdit)}
        />
      )}
    </>
  );
}

function KindDialog({
  kind,
  processKinds,
  plateTypes,
  onSave,
  onCancel,
  blocked,
}: {
  readonly kind: ConsumableKindConfig;
  readonly processKinds: readonly string[];
  readonly plateTypes: readonly string[];
  readonly onSave: (setup: KindSetup) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<KindDraft>(() => kindDraftOf(kind));
  const problem = kindProblem(draft, kind);
  return (
    <FormDialog title={say({ ja: `${kind.name} の設定`, en: `Settings of ${kind.name}` })} onCancel={onCancel}>
      <Choice label={say({ ja: '加工の種類', en: 'Processing type' })} value={draft.processKind} options={processKinds} onChange={(processKind) => setDraft((d) => ({ ...d, processKind }))} />
      {kind.hasVarieties && kind.setup !== null && <p className="m-0 text-[13px] text-ink-muted">{say({ ja: '品種があるあいだは、加工の種類を変えられません。', en: 'The processing type cannot be changed while there are varieties.' })}</p>}
      {kind.carriage === 'plate' ? (
        <Choice label={say({ ja: 'プレートの種類', en: 'Plate type' })} value={draft.plate} options={plateTypes} onChange={(plate) => setDraft((d) => ({ ...d, plate }))} />
      ) : (
        <>
          <TextField label={say({ ja: 'キャリアの種類', en: 'Carrier type' })} value={draft.carrier} onChange={(carrier) => setDraft((d) => ({ ...d, carrier }))} />
          <TextField label={say({ ja: 'キャリアに入る個数', en: 'Count per carrier' })} numeric value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
        </>
      )}
      <FormFooter blocked={blocked} problem={problem} saveLabel={say({ ja: '消耗品の種類の設定を保存する', en: 'Save consumable type settings' })} onCancel={onCancel} onSave={() => onSave(kindSetupOf(draft, kind))} />
    </FormDialog>
  );
}
