import { say } from '../../../shared/i18n/language';
import { useState } from 'react';
import { deviceWorkProblem, WORK_FORMS, workFormName, type DeviceWorkDraft, type DeviceWorkSetting, type WorkForm } from '../workConfig';
import { needsPermission } from '../../../shared/utils/sendBlocked';
import { useOpenTarget } from '../../../shared/utils/useOpenTarget';
import { ConfirmDialog } from '../../../shared/components/ConfirmDialog';
import { Choice, FormDialog, FormFooter, plainButton, RowActions, td, TextField } from '../../../shared/components/forms';
import { CarrierField, num, RowButtons, Table, saveBlocked, type TabProps } from '../../tool/settings/parts';

/**
 * 開いているダイアログ（ワークの設定を決める・変える、外す）。装置は ID だけ持ち、描くたびと送るときに今の様子から引き直す
 * （決めるか変えるかも、送るときの設定のあるなしで決める）。revision は、開いたときのタブの版（送るときに添える）。
 */
type Dialog = { readonly kind: 'edit' | 'remove'; readonly device: string; readonly revision: string };

/** 装置のワークのタブ（ワークの形ごとの運ぶキャリアの種類と、装置ごとのワークの設定）。 */
export function DeviceWorkTab({ data, context }: TabProps) {
  const settingOf = (device: string) => data.deviceWorkSettings.find((w) => w.device === device) ?? null;
  // 外すのを確かめているあいだに設定がなくなったとき、決める・変える画面を開いているあいだに装置がなくなったときは、送らずに閉じて知らせる
  const [opened, setOpened] = useOpenTarget(
    (d: Dialog) => {
      const setting = settingOf(d.device);
      return (d.kind === 'remove' ? setting !== null : data.devices.some((x) => x.id === d.device)) ? { setting } : undefined;
    },
    (d) =>
      context.inform(
        d.kind === 'remove'
          ? say({ ja: `${d.device} のワークの設定は、もうありません（ほかの画面で変えられたかもしれません）。外しませんでした。`, en: `The workpiece settings of ${d.device} no longer exist (they may have been changed on another screen). Nothing was removed.` })
          : say({ ja: `${d.device} は、もうありません（ほかの画面で変えられたかもしれません）。変えませんでした。`, en: `${d.device} no longer exists (it may have been changed on another screen). It was not changed.` }),
      ),
  );
  const { canAdd, canEdit, canDelete } = context.actions;
  const serverEnabled = context.sendBlocked === null;
  const open = (kind: Dialog['kind'], device: string) => setOpened({ kind, device, revision: context.revision });
  const close = () => setOpened(null);
  const removeBlocked = canDelete ? context.sendBlocked : needsPermission(say({ ja: 'ワークの設定を外す', en: 'Removing workpiece settings' }));
  return (
    <>
      <div className="flex flex-col gap-2">
        <CarrierField
          label={say({ ja: 'フレームに載っているワークを運ぶキャリアの種類', en: 'Carrier type for workpieces on frames' })}
          missing={say({ ja: 'まだ決めていないので、フレームに載っているワークを運べません。', en: 'It has not been chosen yet, so workpieces on frames cannot be transported.' })}
          current={data.workCarriers.framed}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => context.operate({ kind: 'setWorkCarrier', form: 'framed', carrier }, context.revision)}
        />
        <CarrierField
          label={say({ ja: 'そのまま搬送するワークを運ぶキャリアの種類', en: 'Carrier type for bare workpieces' })}
          missing={say({ ja: 'まだ決めていないので、そのまま搬送するワークを運べません。', en: 'It has not been chosen yet, so bare workpieces cannot be transported.' })}
          current={data.workCarriers.bare}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => context.operate({ kind: 'setWorkCarrier', form: 'bare', carrier }, context.revision)}
        />
      </div>
      <Table
        note={say({ ja: 'ワークを扱う装置だけが、ワークの設定を持ちます。形は、フレームに載っているか、そのままかです。持てる数は、装置にあるワークすべてと、届ける途中のワークを数えます。装置そのものは、装置のタブで加えて消します。', en: 'Only devices that handle workpieces have workpiece settings. The shape is either on a frame or bare. The capacity counts all workpieces at the device and those on their way. Add and delete devices themselves on the devices tab.' })}
        addLabel={null}
        allowed={false}
        onAdd={() => undefined}
        columns={[say({ ja: '装置', en: 'Device' }), say({ ja: '受け取る形', en: 'Input shape' }), say({ ja: '出す形', en: 'Output shape' }), say({ ja: '持てる数', en: 'Capacity' })]}
        notice={context.notice}
      >
        {data.devices.map((d) => {
          const setting = settingOf(d.id);
          return (
            <tr key={d.id} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{d.id}</td>
              <td className={td}>{setting === null ? say({ ja: '扱わない', en: 'Not handled' }) : workFormName(setting.input)}</td>
              <td className={td}>{setting === null ? '－' : workFormName(setting.output)}</td>
              <td className={`${td} ${num}`}>{setting === null ? '－' : setting.capacity}</td>
              <td className="px-3 py-1.5">
                {setting === null ? (
                  <RowActions reason={null}>
                    <button type="button" disabled={!serverEnabled || !canAdd} onClick={() => open('edit', d.id)} className={plainButton}>
                      {say({ ja: '決める', en: 'Set up' })}
                    </button>
                  </RowActions>
                ) : (
                  <RowButtons
                    context={context}
                    reason={null}
                    onChange={() => open('edit', d.id)}
                    onDelete={null}
                    extra={
                      <button type="button" disabled={!serverEnabled || !canDelete} onClick={() => open('remove', d.id)} className={plainButton}>
                        {say({ ja: '外す', en: 'Remove' })}
                      </button>
                    }
                  />
                )}
              </td>
            </tr>
          );
        })}
      </Table>
      {opened?.key.kind === 'edit' && (
        <DeviceWorkDialog
          device={opened.key.device}
          target={opened.target.setting}
          onSave={(setting) => {
            close();
            context.operate({ kind: opened.target.setting === null ? 'addDeviceWork' : 'editDeviceWork', setting }, opened.key.revision);
          }}
          onCancel={close}
          blocked={saveBlocked(context, opened.target.setting === null ? canAdd : canEdit)}
        />
      )}
      {opened?.key.kind === 'remove' && (
        <ConfirmDialog
          title={say({ ja: `${opened.key.device} のワークの設定を外しますか？`, en: `Remove the workpiece settings of ${opened.key.device}?` })}
          body={say({ ja: '外すと、この装置はワークを扱わなくなります（レシピに使えなくなります）。', en: 'This device will no longer handle workpieces (it cannot be used in recipes).' })}
          confirmLabel={say({ ja: 'ワークの設定を外す', en: 'Remove workpiece settings' })}
          tone="danger"
          blocked={removeBlocked}
          onConfirm={() => {
            close();
            context.operate({ kind: 'deleteDeviceWork', device: opened.key.device }, opened.key.revision);
          }}
          onCancel={close}
        />
      )}
    </>
  );
}

/** 装置のワークの設定を決める・変える。形は既定の値を置かず、必ず選ぶ。持てる数は 1 から始める。 */
function DeviceWorkDialog({
  device,
  target,
  onSave,
  onCancel,
  blocked,
}: {
  readonly device: string;
  readonly target: DeviceWorkSetting | null;
  readonly onSave: (setting: DeviceWorkSetting) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [draft, setDraft] = useState<DeviceWorkDraft>(
    target === null ? { input: '', output: '', capacity: '1' } : { input: target.input, output: target.output, capacity: String(target.capacity) },
  );
  const problem = deviceWorkProblem(draft);
  return (
    <FormDialog title={say({ ja: `${device} のワークの設定を${target === null ? say({ ja: '決める', en: 'Set up' }) : say({ ja: '変える', en: 'Change' })}`, en: `${target === null ? say({ ja: '決める', en: 'Set up' }) : say({ ja: '変える', en: 'Change' })} the workpiece settings of ${device}` })} onCancel={onCancel}>
      <Choice label={say({ ja: '受け取る形', en: 'Input shape' })} value={draft.input} options={WORK_FORMS} onChange={(input) => setDraft((d) => ({ ...d, input: input as WorkForm | '' }))} />
      <Choice label={say({ ja: '出す形', en: 'Output shape' })} value={draft.output} options={WORK_FORMS} onChange={(output) => setDraft((d) => ({ ...d, output: output as WorkForm | '' }))} />
      <TextField label={say({ ja: '持てる数', en: 'Capacity' })} value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel={say({ ja: 'ワークの設定を保存する', en: 'Save workpiece settings' })}
        onCancel={onCancel}
        onSave={() => {
          if (draft.input !== '' && draft.output !== '') {
            onSave({ device, input: draft.input, output: draft.output, capacity: Number(draft.capacity.trim()) });
          }
        }}
      />
    </FormDialog>
  );
}
