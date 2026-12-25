import { useState } from 'react';
import { Choice, FormDialog, FormFooter, note, TextField } from '../../shared/components/forms';
import { PlaceFields } from '../../shared/components/PlaceFields';
import type { CorrectedPlaceOnly, WorkView } from './api/worksSnapshot';
import { PLACE_KINDS, PLACE_ONLY_KINDS, placeTargetName, readDesignation, readLocation, readPlaceOnly, readPriority, readWorkId, type CorrectedLocation, type Designation, type WorkInput } from './work';

/** まだ送れないわけ（送れるなら null）。 */
function problemOf(input: WorkInput<unknown>): string | null {
  return input.kind === 'problem' ? input.text : null;
}

/** 入庫したワークに指定する。 */
export function DesignateDialog({
  work,
  recipes,
  sizes,
  onSave,
  onCancel,
  blocked,
}: {
  readonly work: WorkView;
  readonly recipes: readonly string[];
  readonly sizes: readonly string[];
  readonly onSave: (designation: Designation) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [recipe, setRecipe] = useState('');
  const [size, setSize] = useState('');
  const [priority, setPriority] = useState('');
  const input = readDesignation(recipe, size, priority);
  return (
    <FormDialog title={`${work.id} に指定する`} onCancel={onCancel}>
      <Choice label="レシピ" value={recipe} options={recipes} onChange={setRecipe} />
      <Choice label="サイズ" value={size} options={sizes} onChange={setSize} />
      <TextField label="優先度（空なら順位なし）" value={priority} onChange={setPriority} />
      <FormFooter blocked={blocked} problem={problemOf(input)} saveLabel="指定する" onCancel={onCancel} onSave={() => input.kind === 'ready' && onSave(input.value)} />
    </FormDialog>
  );
}

export function PriorityDialog({
  work,
  onSave,
  onCancel,
  blocked,
}: {
  readonly work: WorkView;
  readonly onSave: (priority: number | null) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [priority, setPriority] = useState(work.designation?.priority === null || work.designation === null ? '' : String(work.designation.priority));
  const input = readPriority(priority);
  return (
    <FormDialog title={`${work.id} の優先度を変える`} onCancel={onCancel}>
      <TextField label="優先度（空なら順位なし）" value={priority} onChange={setPriority} />
      <FormFooter blocked={blocked} problem={problemOf(input)} saveLabel="優先度を保存する" onCancel={onCancel} onSave={() => input.kind === 'ready' && onSave(input.value)} />
    </FormDialog>
  );
}

/**
 * 異常のワークの所在と、終わった工程の数を直す。レシピと合うかは、サーバーが確かめる
 * （加工中なら次の工程の装置、加工が終わったなら最後に終えた工程の装置、ローダーなら工程がないか、すべて終わったとき）。
 */
export function LocationDialog({
  work,
  loaders,
  devices,
  onSave,
  onCancel,
  blocked,
}: {
  readonly work: WorkView;
  readonly loaders: readonly string[];
  readonly devices: readonly string[];
  readonly onSave: (location: CorrectedLocation) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const total = work.designation?.totalSteps ?? 0;
  const [kind, setKind] = useState('');
  const [target, setTarget] = useState('');
  const [steps, setSteps] = useState(String(work.designation?.completedSteps ?? 0));
  const targetName = placeTargetName(kind);
  const input = readLocation(kind, target, steps, total);
  return (
    <FormDialog title={`${work.id} の所在を直す`} onCancel={onCancel}>
      <p className={note}>
        現物を確かめて、今ある場所と、終わった工程の数を入れてください。直したら、レシピの続きから運びます。加工が始まっていた要確認のワークは「装置の上で加工中」に直します（加工のリクエストは出しません）。
      </p>
      <PlaceFields
        kinds={PLACE_KINDS}
        kind={kind}
        target={target}
        targetName={targetName}
        targets={targetName === 'ローダー' ? loaders : devices}
        onChange={(k, t) => {
          setKind(k);
          setTarget(t);
        }}
      />
      <TextField label={`終わった工程の数（全 ${total}）`} value={steps} onChange={setSteps} />
      <FormFooter blocked={blocked} problem={problemOf(input)} saveLabel="所在を保存する" onCancel={onCancel} onSave={() => input.kind === 'ready' && onSave(input.value)} />
    </FormDialog>
  );
}

/**
 * ワークの搬送が上位と連携しているときの、異常のワークの所在の手直し。所在（ローダーか装置と、シリアルナンバー）だけを選ぶ
 * （レシピを持たないので、加工の段階と終わった工程の数は出さない。直した所在は、サーバーが上位へ報告する）。
 */
export function PlaceDialog({
  work,
  loaders,
  devices,
  onSave,
  onCancel,
  blocked,
}: {
  readonly work: WorkView;
  readonly loaders: readonly string[];
  readonly devices: readonly string[];
  readonly onSave: (place: CorrectedPlaceOnly) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [kind, setKind] = useState('');
  const [target, setTarget] = useState('');
  const targetName = placeTargetName(kind);
  const input = readPlaceOnly(kind, target);
  return (
    <FormDialog title={`${work.id} の所在を直す`} onCancel={onCancel}>
      <p className={note}>現物を確かめて、今ある場所を選んでください。直した所在は、上位システムへ報告します。</p>
      <PlaceFields
        kinds={PLACE_ONLY_KINDS}
        kind={kind}
        target={target}
        targetName={targetName}
        targets={targetName === 'ローダー' ? loaders : devices}
        onChange={(k, t) => {
          setKind(k);
          setTarget(t);
        }}
      />
      <FormFooter blocked={blocked} problem={problemOf(input)} saveLabel="所在を保存する" onCancel={onCancel} onSave={() => input.kind === 'ready' && onSave(input.value)} />
    </FormDialog>
  );
}

export function RenameDialog({
  work,
  existing,
  onSave,
  onCancel,
  blocked,
}: {
  readonly work: WorkView;
  readonly existing: readonly string[];
  readonly onSave: (id: string) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [id, setId] = useState('');
  const input = readWorkId(id, existing);
  return (
    <FormDialog title={`${work.id} の ID を直す`} onCancel={onCancel}>
      <TextField label="本当の ID" value={id} onChange={setId} />
      <FormFooter blocked={blocked} problem={problemOf(input)} saveLabel="ID を保存する" onCancel={onCancel} onSave={() => input.kind === 'ready' && onSave(input.value)} />
    </FormDialog>
  );
}
