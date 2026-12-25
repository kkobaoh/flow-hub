import { useState } from 'react';
import { Choice, FormDialog, FormFooter, note, TextField } from '../../../shared/components/forms';
import { ConditionChoice } from '../ConditionChoice';
import { draftOfRecord, locationKey, locationLabel, recordProblem, type ConsumableLocation, type ConsumableRecord, type RecordDraft, type RecordMode } from '../consumables';
import type { Condition } from '../station';

/** 登録・直すときに送る記録。 */
export interface RecordInput {
  readonly id: string;
  readonly variety: string;
  readonly condition: Condition;
  readonly location: ConsumableLocation;
}

/** 手入力で登録する（record が null）か、記録を直す画面。 */
export function RecordDialog({
  record,
  existingIds,
  locations,
  varieties,
  onSave,
  onCancel,
  blocked,
}: {
  readonly record: ConsumableRecord | null;
  readonly existingIds: readonly string[];
  readonly locations: readonly ConsumableLocation[];
  readonly varieties: readonly string[];
  readonly onSave: (input: RecordInput) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [original] = useState<RecordDraft>(() => (record === null ? { id: '', variety: '', condition: null, location: '' } : draftOfRecord(record)));
  const [draft, setDraft] = useState<RecordDraft>(original);
  const mode: RecordMode = record === null ? { mode: 'register', existingIds } : { mode: 'edit', original };
  const chosen = locations.find((l) => locationKey(l) === draft.location);
  // 開いているあいだに、選んだところがふさがった・なくなったら、選び直してもらう
  const problem = recordProblem(draft, mode) ?? (chosen === undefined ? '選んだ所在は、もう選べません。選び直してください。' : null);

  return (
    <FormDialog title={record === null ? '手入力で登録する' : `${record.id} の記録を直す`} onCancel={onCancel}>
      <p className={note}>現物と合わない記録を直します。所在は、ステーションか、装置のストッカーの空いているところか、プレートがある置き場所から選びます。</p>
      <div className="flex flex-col gap-3">
        {record === null && <TextField label="ID" value={draft.id} onChange={(id) => setDraft((d) => ({ ...d, id }))} />}
        <Choice label="品種" value={draft.variety} options={varieties} onChange={(variety) => setDraft((d) => ({ ...d, variety }))} />
        <ConditionChoice value={draft.condition} onChange={(condition) => setDraft((d) => ({ ...d, condition }))} />
        <Choice
          label="所在"
          value={draft.location}
          options={locations.map((l) => [locationKey(l), locationLabel(l)] as const)}
          onChange={(location) => setDraft((d) => ({ ...d, location }))}
        />
      </div>
      <FormFooter
        blocked={blocked}
        problem={problem}
        saveLabel="記録を保存する"
        onCancel={onCancel}
        onSave={() => {
          if (chosen !== undefined && draft.condition !== null) {
            onSave({ id: draft.id.trim(), variety: draft.variety, condition: draft.condition, location: chosen });
          }
        }}
      />
    </FormDialog>
  );
}
