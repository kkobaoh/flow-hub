import { useEffect, useState } from 'react';
import { deviceWorkProblem, WORK_FORMS, workFormName, type DeviceWorkDraft, type DeviceWorkSetting, type WorkForm } from '../../features/tool/config';
import { ConfirmDialog } from '../../shared/components/ConfirmDialog';
import { Choice, FormDialog, FormFooter, plainButton, RowActions, td, TextField } from '../../shared/components/forms';
import { CarrierField, num, RowButtons, Table, type TabProps } from './parts';

/** 開いているダイアログ（ワークの設定を決める・変える、外す）。 */
type Dialog = { readonly kind: 'edit'; readonly device: string; readonly target: DeviceWorkSetting | null } | { readonly kind: 'remove'; readonly device: string };

/** 装置のワークのタブ（ワークの形ごとの運ぶキャリアの種類と、装置ごとのワークの設定）。 */
export function DeviceWorkTab({ data, context }: TabProps) {
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const { canAdd, canEdit, canDelete } = context.actions;
  const { serverEnabled } = context;
  const close = () => setDialog(null);
  // 外すのを確かめているあいだも、ワークの設定は今の様子から引き直す。なくなっていたら閉じて知らせる
  const removing = dialog?.kind === 'remove' && data.deviceWorkSettings.some((w) => w.device === dialog.device);
  const goneDevice = dialog?.kind === 'remove' && !removing ? dialog.device : null;
  const { inform } = context;
  useEffect(() => {
    if (goneDevice !== null) {
      setDialog(null);
      inform?.(`${goneDevice} のワークの設定は、もうありません（ほかの画面で変えられたかもしれません）。外しませんでした。`);
    }
  }, [goneDevice, inform]);
  const removeBlocked = !canDelete
    ? 'ワークの設定を外すには操作権限が必要です。'
    : !serverEnabled
      ? 'サーバーとつながっていないか、送って結果を待っているので、今は外せません。'
      : null;
  return (
    <>
      <div className="flex flex-col gap-2">
        <CarrierField
          label="フレームに載っているワークを運ぶキャリアの種類"
          missing="まだ決めていないので、フレームに載っているワークを運べません。"
          current={data.workCarriers.framed}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => context.operate({ kind: 'setWorkCarrier', form: 'framed', carrier })}
        />
        <CarrierField
          label="そのまま搬送するワークを運ぶキャリアの種類"
          missing="まだ決めていないので、そのまま搬送するワークを運べません。"
          current={data.workCarriers.bare}
          disabled={!serverEnabled || !canEdit}
          onSave={(carrier) => context.operate({ kind: 'setWorkCarrier', form: 'bare', carrier })}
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
                    <button type="button" disabled={!serverEnabled || !canAdd} onClick={() => setDialog({ kind: 'edit', device: d.id, target: null })} className={plainButton}>
                      決める
                    </button>
                  </RowActions>
                ) : (
                  <RowButtons
                    context={context}
                    reason={null}
                    onChange={() => setDialog({ kind: 'edit', device: d.id, target: setting })}
                    onDelete={null}
                    extra={
                      <button type="button" disabled={!serverEnabled || !canDelete} onClick={() => setDialog({ kind: 'remove', device: d.id })} className={plainButton}>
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
      {dialog?.kind === 'edit' && serverEnabled && (dialog.target === null ? canAdd : canEdit) && (
        <DeviceWorkDialog
          device={dialog.device}
          target={dialog.target}
          onSave={(setting) => {
            const adding = dialog.target === null;
            close();
            context.operate({ kind: adding ? 'addDeviceWork' : 'editDeviceWork', setting });
          }}
          onCancel={close}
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
            const device = dialog.device;
            close();
            context.operate({ kind: 'deleteDeviceWork', device });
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
}: {
  readonly device: string;
  readonly target: DeviceWorkSetting | null;
  readonly onSave: (setting: DeviceWorkSetting) => void;
  readonly onCancel: () => void;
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
