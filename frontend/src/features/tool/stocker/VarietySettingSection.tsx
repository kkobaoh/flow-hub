import { say, sayEach } from '../../../shared/i18n/language';
import { DataTable } from '../../../shared/components/DataTable';
import { widePlainButton as plainButton } from '../../../shared/components/forms';
import type { Permissions } from '../../auth/permissions';
import { draftOf, settingProblem, slotCapacity, toSaved, type DeviceInside, type DraftRow, type SavedRow, type SettingRow } from '../devices';
import { NumberInput, SettingFooter, SettingFrame, useSettingDraft, VarietyAdder } from './SettingEditor';

const statusLabel: Record<SettingRow['status'], string> = sayEach({
  enough: { ja: '足りている', en: 'Enough' },
  short: { ja: '足りない（届ける）', en: 'Short (to deliver)' },
  excess: { ja: '設定より多い', en: 'More than the setting' },
  notInSetting: { ja: '設定にない（回収する）', en: 'Not in the settings (to collect)' },
});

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
      title={say({ ja: 'ストッカーの設定', en: 'Stocker settings' })}
      beginLabel={say({ ja: '設定を変える（段取り替え）', en: 'Change settings (setup change)' })}
      editing={draft !== null}
      blocked={blocked}
      explanation={say({ ja: `どの品種を何個置いておくかを決めます。設定を変えると、足りないものを届け、設定にないものを回収します。${capacity === null ? '' : say({ ja: `スロットは ${capacity} 個あります。`, en: `There are ${capacity} slots. ` })}優先度は、生産を止めないための順位です（1 が一番先。空なら設定しない）。搬送は、優先度の順、同じなら必要になった順に動きます。`, en: `Sets how many of each variety to keep. After a change, what is short is delivered and what is not in the settings is collected. ${capacity === null ? '' : say({ ja: `スロットは ${capacity} 個あります。`, en: `There are ${capacity} slots. ` })}The priority is used to keep production running (1 comes first; leave empty for none). Transports run in priority order, then in the order they became needed.` })}
      onBegin={() => begin(draftOf(device.setting))}
    >
      <DataTable columns={[say({ ja: '品種', en: 'Variety' }), say({ ja: '設定の個数', en: 'Setting' }), say({ ja: 'ある新品（届ける途中を含む）', en: 'New items present (including those being delivered)' }), say({ ja: '状態', en: 'Status' }), say({ ja: '優先度', en: 'Priority' })]} buttons={draft === null ? null : say({ ja: '外す', en: 'Remove' })} minWidth="min-w-[600px]">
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
                  <NumberInput label={say({ ja: `${r.variety} の設定の個数`, en: `Setting for ${r.variety}` })} min={0} value={r.target} onChange={(v) => edit(r.variety, { target: v })} />
                </td>
                <td className="px-3 py-2 font-number text-[17px] font-semibold">{current(r.variety)?.have ?? 0}</td>
                <td className="px-3 py-2 text-ink-muted">{current(r.variety) ? statusLabel[current(r.variety)!.status] : say({ ja: '加える品種', en: 'Variety to add' })}</td>
                <td className="px-3 py-2">
                  <NumberInput label={say({ ja: `${r.variety} の優先度`, en: `Priority of ${r.variety}` })} min={1} value={r.priority} placeholder={say({ ja: 'なし', en: 'None' })} onChange={(v) => edit(r.variety, { priority: v })} />
                </td>
                <td className="px-3 py-2 text-right">
                  <button
                    type="button"
                    aria-label={say({ ja: `${r.variety} を設定から外す`, en: `Remove ${r.variety} from the settings` })}
                    onClick={() => change((d) => d.filter((x) => x.variety !== r.variety))}
                    className={plainButton}
                  >
                    {say({ ja: '外す', en: 'Remove' })}
                  </button>
                </td>
              </tr>
            ))}
      </DataTable>
      {draft === null && device.setting.length === 0 && <p className="m-0 py-3 text-sm text-ink-muted">{say({ ja: 'まだ設定していません。設定するまでは、届けることも回収することもしません。', en: 'Not set yet. Nothing is delivered or collected until it is set.' })}</p>}

      {draft !== null && (
        <SettingFooter
          problem={problem}
          notice={notice}
          blocked={blocked}
          saving={saving}
          saveLabel={say({ ja: '設定を保存する', en: 'Save settings' })}
          onCancel={cancel}
          onSave={() => save((opened) => onSave(toSaved(draft), opened))}
        >
          <VarietyAdder label={say({ ja: '加える品種', en: 'Variety to add' })} choices={addable} onAdd={(variety) => change((d) => [...d, { variety, target: '', priority: '' }])} />
        </SettingFooter>
      )}
    </SettingFrame>
  );
}
