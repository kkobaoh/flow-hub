import { DataTable } from '../../../shared/components/DataTable';
import { widePlainButton as plainButton } from '../../../shared/components/forms';
import type { Permissions } from '../../auth/permissions';
import { draftOf, settingProblem, slotCapacity, toSaved, type DeviceInside, type DraftRow, type SavedRow, type SettingRow } from '../devices';
import { NumberInput, SettingFooter, SettingFrame, useSettingDraft, VarietyAdder } from './SettingEditor';

const statusLabel: Record<SettingRow['status'], string> = {
  enough: '足りている',
  short: '足りない（届ける）',
  excess: '設定より多い',
  notInSetting: '設定にない（回収する）',
};

const statusTone: Record<SettingRow['status'], string> = {
  enough: 'text-running',
  short: 'text-attention',
  excess: 'text-graphite',
  notInSetting: 'text-attention',
};

/** 品種ごとのストッカーの設定（スロットのストッカー）。品種と個数と優先度を決める。 */
export function VarietySettingSection({
  device,
  varieties,
  permissions,
  offline,
  revision,
  onSave,
}: {
  readonly device: DeviceInside;
  readonly varieties: readonly string[];
  readonly permissions: Permissions;
  readonly offline: boolean;
  /** ストッカーの設定の今の版。 */
  readonly revision: string;
  /** 保存する（revision は、変え始めたときの版）。 */
  readonly onSave: (rows: readonly SavedRow[], revision: string) => Promise<string | null>;
}) {
  const { draft, change, begin, cancel, save, saving, notice, blocked } = useSettingDraft<readonly DraftRow[]>(revision, permissions, offline);
  const capacity = slotCapacity(device);
  const problem = draft === null ? null : settingProblem(draft, capacity);
  const addable = draft === null ? [] : varieties.filter((v) => !draft.some((r) => r.variety === v));
  const current = (variety: string) => device.setting.find((r) => r.variety === variety);

  const edit = (variety: string, values: Partial<Pick<DraftRow, 'target' | 'priority'>>) =>
    change((d) => d.map((r) => (r.variety === variety ? { ...r, ...values } : r)));

  return (
    <SettingFrame
      id="setting-title"
      title="ストッカーの設定"
      beginLabel="設定を変える（段取り替え）"
      editing={draft !== null}
      blocked={blocked}
      explanation={`どの品種を何個置いておくかを決めます。設定を変えると、足りないものを届け、設定にないものを回収します。${capacity === null ? '' : `スロットは ${capacity} 個あります。`}優先度は、生産を止めないための順位です（1 が一番先。空なら設定しない）。搬送は、優先度の順、同じなら必要になった順に動きます。`}
      onBegin={() => begin(draftOf(device.setting))}
    >
      <DataTable columns={['品種', '設定の個数', 'ある新品（届ける途中を含む）', '状態', '優先度']} buttons={draft === null ? null : '外す'} minWidth="min-w-[600px]">
        {draft === null
          ? device.setting.map((r) => (
              <tr key={r.variety} className="border-b border-disabled-border">
                <td className="px-3 py-2.5 font-bold">{r.variety}</td>
                <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{r.status === 'notInSetting' ? '－' : r.target}</td>
                <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{r.have}</td>
                <td className={`px-3 py-2.5 font-bold ${statusTone[r.status]}`}>{statusLabel[r.status]}</td>
                <td className="px-3 py-2.5 font-number text-[17px] font-semibold">{r.priority ?? '－'}</td>
              </tr>
            ))
          : draft.map((r) => (
              <tr key={r.variety} className="border-b border-disabled-border">
                <td className="px-3 py-2 font-bold">{r.variety}</td>
                <td className="px-3 py-2">
                  <NumberInput label={`${r.variety} の設定の個数`} min={0} value={r.target} onChange={(v) => edit(r.variety, { target: v })} />
                </td>
                <td className="px-3 py-2 font-number text-[17px] font-semibold">{current(r.variety)?.have ?? 0}</td>
                <td className="px-3 py-2 text-ink-muted">{current(r.variety) ? statusLabel[current(r.variety)!.status] : '加える品種'}</td>
                <td className="px-3 py-2">
                  <NumberInput label={`${r.variety} の優先度`} min={1} value={r.priority} placeholder="なし" onChange={(v) => edit(r.variety, { priority: v })} />
                </td>
                <td className="px-3 py-2 text-right">
                  <button
                    type="button"
                    aria-label={`${r.variety} を設定から外す`}
                    onClick={() => change((d) => d.filter((x) => x.variety !== r.variety))}
                    className={plainButton}
                  >
                    外す
                  </button>
                </td>
              </tr>
            ))}
      </DataTable>
      {draft === null && device.setting.length === 0 && <p className="m-0 py-3 text-sm text-ink-muted">まだ設定していません。設定するまでは、届けることも回収することもしません。</p>}

      {draft !== null && (
        <SettingFooter
          problem={problem}
          notice={notice}
          blocked={blocked}
          saving={saving}
          saveLabel="設定を保存する"
          onCancel={cancel}
          onSave={() => save((opened) => onSave(toSaved(draft), opened))}
        >
          <VarietyAdder label="加える品種" choices={addable} onAdd={(variety) => change((d) => [...d, { variety, target: '', priority: '' }])} />
        </SettingFooter>
      )}
    </SettingFrame>
  );
}
