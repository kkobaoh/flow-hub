import { useEffect, useState } from 'react';
import { deviceWorkProblem, WORK_FORMS, workFormName, type DeviceWorkDraft, type DeviceWorkSetting, type WorkForm } from '../workConfig';
import { needsPermission } from '../../../shared/utils/sendBlocked';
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
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const { canAdd, canEdit, canDelete } = context.actions;
  const serverEnabled = context.sendBlocked === null;
  const close = () => setDialog(null);
  // 外すのを確かめているあいだも、ワークの設定は今の様子から引き直す。なくなっていたら閉じて知らせる
  const removing = dialog?.kind === 'remove' && data.deviceWorkSettings.some((w) => w.device === dialog.device);
  const goneDevice = dialog?.kind === 'remove' && !removing ? dialog.device : null;
  // 決める・変える画面を開いているあいだに、装置がなくなったら、送らずに閉じて知らせる
  const editingDevice = dialog?.kind === 'edit' && data.devices.some((d) => d.id === dialog.device) ? dialog.device : null;
  const goneEdit = dialog?.kind === 'edit' && editingDevice === null ? dialog.device : null;
  const editingSetting = editingDevice === null ? null : (data.deviceWorkSettings.find((w) => w.device === editingDevice) ?? null);
  const { inform } = context;
  useEffect(() => {
    if (goneDevice !== null) {
      setDialog(null);
      inform?.(`${goneDevice} のワークの設定は、もうありません（ほかの画面で変えられたかもしれません）。外しませんでした。`);
    }
  }, [goneDevice, inform]);
  useEffect(() => {
    if (goneEdit !== null) {
      setDialog(null);
      inform?.(`${goneEdit} は、もうありません（ほかの画面で変えられたかもしれません）。変えませんでした。`);
    }
  }, [goneEdit, inform]);
  const removeBlocked = canDelete ? context.sendBlocked : needsPermission('ワークの設定を外す');
  return (
    <>
      <div className="flex flex-col gap-2">
        <CarrierField
          label="フレームに載っているワークを運ぶキャリアの種類"
          missing="まだ決めていないので、フレームに載っているワークを運べません。"
          current={data.workCarriers.framed}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => context.operate({ kind: 'setWorkCarrier', form: 'framed', carrier }, context.revision)}
        />
        <CarrierField
          label="そのまま搬送するワークを運ぶキャリアの種類"
          missing="まだ決めていないので、そのまま搬送するワークを運べません。"
          current={data.workCarriers.bare}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => context.operate({ kind: 'setWorkCarrier', form: 'bare', carrier }, context.revision)}
        />
      </div>
      <Table
        note="ワークを扱う装置だけが、ワークの設定を持ちます。形は、フレームに載っているか、そのままかです。持てる数は、装置にあるワークすべてと、届ける途中のワークを数えます。装置そのものは、装置のタブで加えて消します。"
        addLabel={null}
        allowed={false}
        onAdd={() => undefined}
        columns={['装置', '受け取る形', '出す形', '持てる数']}
        notice={context.notice}
      >
        {data.devices.map((d) => {
          const setting = data.deviceWorkSettings.find((w) => w.device === d.id) ?? null;
          return (
            <tr key={d.id} className="border-b border-disabled-border">
              <td className={`${td} font-bold`}>{d.id}</td>
              <td className={td}>{setting === null ? '扱わない' : workFormName(setting.input)}</td>
              <td className={td}>{setting === null ? '－' : workFormName(setting.output)}</td>
              <td className={`${td} ${num}`}>{setting === null ? '－' : setting.capacity}</td>
              <td className="px-3 py-1.5">
                {setting === null ? (
                  <RowActions reason={null}>
                    <button type="button" disabled={!serverEnabled || !canAdd} onClick={() => setDialog({ kind: 'edit', device: d.id, revision: context.revision })} className={plainButton}>
                      決める
                    </button>
                  </RowActions>
                ) : (
                  <RowButtons
                    context={context}
                    reason={null}
                    onChange={() => setDialog({ kind: 'edit', device: d.id, revision: context.revision })}
                    onDelete={null}
                    extra={
                      <button type="button" disabled={!serverEnabled || !canDelete} onClick={() => setDialog({ kind: 'remove', device: d.id, revision: context.revision })} className={plainButton}>
                        外す
                      </button>
                    }
                  />
                )}
              </td>
            </tr>
          );
        })}
      </Table>
      {editingDevice !== null && (
        <DeviceWorkDialog
          device={editingDevice}
          target={editingSetting}
          onSave={(setting) => {
            const adding = editingSetting === null;
            const revision = dialog?.revision;
            if (revision === undefined) return;
            close();
            context.operate({ kind: adding ? 'addDeviceWork' : 'editDeviceWork', setting }, revision);
          }}
          onCancel={close}
          blocked={saveBlocked(context, editingSetting === null ? canAdd : canEdit)}
        />
      )}
      {dialog?.kind === 'remove' && removing && (
        <ConfirmDialog
          title={`${dialog.device} のワークの設定を外しますか？`}
          body="外すと、この装置はワークを扱わなくなります（レシピに使えなくなります）。"
          confirmLabel="ワークの設定を外す"
          tone="danger"
          blocked={removeBlocked}
          onConfirm={() => {
            if (removeBlocked !== null) return;
            const { device, revision } = dialog;
            close();
            context.operate({ kind: 'deleteDeviceWork', device }, revision);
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
    <FormDialog title={`${device} のワークの設定を${target === null ? '決める' : '変える'}`} onCancel={onCancel}>
      <Choice label="受け取る形" value={draft.input} options={WORK_FORMS} onChange={(input) => setDraft((d) => ({ ...d, input: input as WorkForm | '' }))} />
      <Choice label="出す形" value={draft.output} options={WORK_FORMS} onChange={(output) => setDraft((d) => ({ ...d, output: output as WorkForm | '' }))} />
      <TextField label="持てる数" value={draft.capacity} onChange={(capacity) => setDraft((d) => ({ ...d, capacity }))} />
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel="ワークの設定を保存する"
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
