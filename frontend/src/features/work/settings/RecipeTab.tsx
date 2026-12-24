import { useState } from 'react';
import type { DeviceConfig } from '../../tool/config';
import { recipeProblems, type DeviceWorkSetting, type RecipeConfig, type RecipeStepDevice } from '../workConfig';
import { Choice, FormDialog, FormFooter, plainButton, td, TextField } from '../../../shared/components/forms';
import { RowButtons, Table, useDeleteConfirm, useEditDialog, saveBlocked, type TabProps } from '../../tool/settings/parts';

/** レシピのタブ（入庫したワークに指定するのはだれかと、レシピ）。 */
export function RecipeTab({ data, context }: TabProps) {
  // 開いているダイアログ（null なら閉じている。target が null なら加える）
  // 変える相手は ID だけ持ち、今届いている様子から引き直す（なくなっていたら、送らずに閉じて知らせる）
  const [editing, setEditing, save] = useEditDialog(context, (id) => data.recipes.find((x) => x.id === id), (x) => x.id);
  const remove = useDeleteConfirm(context, (id) => (data.recipes.some((r) => r.id === id) ? null : 'gone'));
  const { canAdd, canEdit } = context.actions;
  return (
    <>
      <div className="flex flex-col gap-1.5">
        <Choice
          label="入庫したワークに指定するのは"
          value={data.workDesignationSource === 'upstream' ? '上位システム' : '画面'}
          options={['画面', '上位システム']}
          unselected={false}
          disabled={context.sendBlocked !== null || !canEdit}
          // 上位システムとつながないインテグレーテッドでは、「上位システム」にすると、だれも指定できなくなるので、選ばせない（サーバーも断る）
          disabledOptions={data.upstreamDesignation === 'noHostLink' ? ['上位システム'] : []}
          onChange={(source) => context.operate({ kind: 'setDesignationSource', source: source === '上位システム' ? 'upstream' : 'screen' }, context.revision)}
        />
        <p className="m-0 text-[13px] text-ink-muted">入庫したワークにレシピ・サイズ・優先度を指定するのは、現場ごとに画面か上位システムのどちらか1つです。上位システムにすると、「ワーク」の画面では指定できません。</p>
        {data.upstreamDesignation === 'noHostLink' && <p className="m-0 text-[13px] text-ink-muted">上位システムとつないでいないので、「上位システム」は選べません。</p>}
      </div>
      <Table
        note="レシピは、ワークを運ぶ装置の順と、装置ごとのデバイスデータの名前です。工程には、ワークを扱う装置で、装置の種類が同じものだけを並べられます。前の工程の装置が出す形と、次の工程の装置が受け取る形が合わないレシピは保存できません。直しても、加工の途中のワークは入庫したときのレシピのままです。"
        addLabel="レシピを加える"
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={['レシピ', '工程']}
        notice={context.notice}
      >
        {data.recipes.map((r) => (
          <tr key={r.id} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{r.id}</td>
            <td className={td}>{r.steps.map((step, i) => `${i + 1}. ${step.map((d) => d.device).join('・')}`).join(' → ')}</td>
            <td className="px-3 py-1.5">
              <RowButtons
                context={context}
                reason={null}
                onChange={() => setEditing({ target: r })}
                onDelete={() => remove.ask('レシピ', r.id, { kind: 'deleteRecipe', id: r.id })}
              />
            </td>
          </tr>
        ))}
      </Table>
      {remove.dialog}
      {editing !== null && (
        <RecipeDialog
          target={editing.target}
          existing={data.recipes.map((r) => r.id)}
          devices={data.devices}
          settings={data.deviceWorkSettings}
          onSave={(recipe) => {
            const adding = editing.target === null;
            setEditing(null);
            save({ kind: adding ? 'addRecipe' : 'editRecipe', recipe });
          }}
          onCancel={() => setEditing(null)}
          blocked={saveBlocked(context, editing.target === null ? canAdd : canEdit)}
        />
      )}
    </>
  );
}

/** レシピを作る・直す。工程を足して、工程ごとに装置とデバイスデータの名前を並べる。合わないところは、工程ごとに出す。 */
function RecipeDialog({
  target,
  existing,
  devices,
  settings,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: RecipeConfig | null;
  readonly existing: readonly string[];
  readonly devices: readonly DeviceConfig[];
  readonly settings: readonly DeviceWorkSetting[];
  readonly onSave: (recipe: RecipeConfig) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const blank: RecipeStepDevice = { device: '', data: '' };
  const [id, setId] = useState(target?.id ?? '');
  const [steps, setSteps] = useState<readonly (readonly RecipeStepDevice[])[]>(target?.steps ?? [[blank]]);
  const draft = { id: id.trim(), steps: steps.map((step) => step.map((d) => ({ device: d.device, data: d.data.trim() }))) };
  const problems = recipeProblems(draft, existing, target === null, settings, devices);
  // 選べるのは、ワークを扱う装置（シリアルナンバーの順）
  const choices = settings.map((s) => s.device).sort((a, b) => a.localeCompare(b));
  const setStep = (i: number, next: readonly RecipeStepDevice[]) => setSteps((all) => all.map((s, k) => (k === i ? next : s)));
  return (
    <FormDialog title={target === null ? 'レシピを加える' : `${target.id} を直す`} onCancel={onCancel}>
      {target === null && <TextField label="レシピの名前" value={id} onChange={setId} />}
      {steps.map((step, i) => (
        <fieldset key={i} className="flex flex-col gap-2 rounded-md border border-line p-3">
          <legend className="px-1 text-sm font-bold">工程{i + 1}</legend>
          {step.map((d, j) => (
            <div key={j} className="flex flex-wrap items-end gap-2">
              <Choice
                label={`工程${i + 1} の装置${j + 1}`}
                value={d.device}
                options={choices}
                onChange={(device) => setStep(i, step.map((x, k) => (k === j ? { ...x, device } : x)))}
              />
              <TextField
                label={`工程${i + 1} の装置${j + 1} のデバイスデータの名前`}
                value={d.data}
                onChange={(data) => setStep(i, step.map((x, k) => (k === j ? { ...x, data } : x)))}
              />
              <button type="button" className={plainButton} disabled={step.length === 1} onClick={() => setStep(i, step.filter((_, k) => k !== j))}>
                この装置を外す
              </button>
            </div>
          ))}
          <div className="flex gap-2">
            <button type="button" className={plainButton} onClick={() => setStep(i, [...step, blank])}>
              装置を足す
            </button>
            <button type="button" className={plainButton} disabled={steps.length === 1} onClick={() => setSteps((all) => all.filter((_, k) => k !== i))}>
              この工程を外す
            </button>
          </div>
        </fieldset>
      ))}
      <button type="button" className={plainButton} onClick={() => setSteps((all) => [...all, [blank]])}>
        工程を足す
      </button>
      {problems.length > 1 && (
        <ul className="m-0 flex list-disc flex-col gap-1 pl-5 text-sm font-bold text-attention">
          {problems.map((p) => (
            <li key={p}>{p}</li>
          ))}
        </ul>
      )}
      <FormFooter blocked={blocked} problem={problems[0] ?? null} saveLabel="レシピを保存する" onCancel={onCancel} onSave={() => onSave(draft)} />
    </FormDialog>
  );
}
