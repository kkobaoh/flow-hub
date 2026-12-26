import { say, together } from '../../../shared/i18n/language';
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
  const screen = say({ ja: '画面', en: 'Screen' });
  const upstream = say({ ja: '上位システム', en: 'Host system' });
  return (
    <>
      <div className="flex flex-col gap-1.5">
        <Choice
          label={say({ ja: '入庫したワークに指定するのは', en: 'Who makes designations for received workpieces' })}
          value={data.workDesignationSource === 'upstream' ? upstream : screen}
          options={[screen, upstream]}
          unselected={false}
          disabled={context.sendBlocked !== null || !canEdit}
          // 上位システムとつながないインテグレーテッドでは、「上位システム」にすると、だれも指定できなくなるので、選ばせない（サーバーも断る）
          disabledOptions={data.upstreamDesignation === 'noHostLink' ? [upstream] : []}
          onChange={(source) => context.operate({ kind: 'setDesignationSource', source: source === upstream ? 'upstream' : 'screen' }, context.revision)}
        />
        <p className="m-0 text-[13px] text-ink-muted">{say({ ja: '入庫したワークにレシピ・サイズ・優先度を指定するのは、現場ごとに画面か上位システムのどちらか1つです。上位システムにすると、「ワーク」の画面では指定できません。', en: 'For each site, either the screen or the host system designates the recipe, size and priority of received workpieces. If you choose the host system, designations cannot be made on the "Workpieces" screen.' })}</p>
        {data.upstreamDesignation === 'noHostLink' && <p className="m-0 text-[13px] text-ink-muted">{say({ ja: '上位システムとつないでいないので、「上位システム」は選べません。', en: 'No host system is connected, so "Host system" cannot be chosen.' })}</p>}
      </div>
      <Table
        note={say({ ja: 'レシピは、ワークを運ぶ装置の順と、装置ごとのデバイスデータの名前です。工程には、ワークを扱う装置で、装置の種類が同じものだけを並べられます。前の工程の装置が出す形と、次の工程の装置が受け取る形が合わないレシピは保存できません。直しても、加工の途中のワークは入庫したときのレシピのままです。', en: 'A recipe is the order of devices a workpiece goes through and the device data name for each device. One step can list only devices that handle workpieces and have the same device type. A recipe cannot be saved if the output shape of one step does not match the input shape of the next. After a change, workpieces already in process keep the recipe they were received with.' })}
        addLabel={say({ ja: 'レシピを加える', en: 'Add recipe' })}
        allowed={canAdd && context.sendBlocked === null}
        onAdd={() => setEditing({ target: null })}
        columns={[say({ ja: 'レシピ', en: 'Recipe' }), say({ ja: '工程', en: 'Steps' })]}
        notice={context.notice}
      >
        {data.recipes.map((r) => (
          <tr key={r.id} className="border-b border-disabled-border">
            <td className={`${td} font-bold`}>{r.id}</td>
            <td className={td}>{r.steps.map((step, i) => `${i + 1}. ${together(...step.map((d) => d.device))}`).join(' → ')}</td>
            <td className="px-3 py-1.5">
              <RowButtons
                context={context}
                reason={null}
                onChange={() => setEditing({ target: r })}
                onDelete={() => remove.ask(say({ ja: 'レシピ', en: 'recipe' }), r.id, { kind: 'deleteRecipe', id: r.id })}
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
    <FormDialog title={target === null ? say({ ja: 'レシピを加える', en: 'Add recipe' }) : say({ ja: `${target.id} を直す`, en: `Change ${target.id}` })} onCancel={onCancel}>
      {target === null && <TextField label={say({ ja: 'レシピの名前', en: 'Recipe name' })} value={id} onChange={setId} />}
      {steps.map((step, i) => (
        <fieldset key={i} className="flex flex-col gap-2 rounded-md border border-line p-3">
          <legend className="px-1 text-sm font-bold">{say({ ja: `工程${i + 1}`, en: `Step ${i + 1}` })}</legend>
          {step.map((d, j) => (
            <div key={j} className="flex flex-wrap items-end gap-2">
              <Choice
                label={say({ ja: `工程${i + 1} の装置${j + 1}`, en: `Step ${i + 1} device ${j + 1}` })}
                value={d.device}
                options={choices}
                onChange={(device) => setStep(i, step.map((x, k) => (k === j ? { ...x, device } : x)))}
              />
              <TextField
                label={say({ ja: `工程${i + 1} の装置${j + 1} のデバイスデータの名前`, en: `Device data name for step ${i + 1} device ${j + 1}` })}
                value={d.data}
                onChange={(data) => setStep(i, step.map((x, k) => (k === j ? { ...x, data } : x)))}
              />
              <button type="button" className={plainButton} disabled={step.length === 1} onClick={() => setStep(i, step.filter((_, k) => k !== j))}>
                {say({ ja: 'この装置を外す', en: 'Remove this device' })}
              </button>
            </div>
          ))}
          <div className="flex gap-2">
            <button type="button" className={plainButton} onClick={() => setStep(i, [...step, blank])}>
              {say({ ja: '装置を足す', en: 'Add device' })}
            </button>
            <button type="button" className={plainButton} disabled={steps.length === 1} onClick={() => setSteps((all) => all.filter((_, k) => k !== i))}>
              {say({ ja: 'この工程を外す', en: 'Remove this step' })}
            </button>
          </div>
        </fieldset>
      ))}
      <button type="button" className={plainButton} onClick={() => setSteps((all) => [...all, [blank]])}>
        {say({ ja: '工程を足す', en: 'Add step' })}
      </button>
      {problems.length > 1 && (
        <ul className="m-0 flex list-disc flex-col gap-1 pl-5 text-sm font-bold text-attention">
          {problems.map((p) => (
            <li key={p}>{p}</li>
          ))}
        </ul>
      )}
      <FormFooter blocked={blocked} problem={problems[0] ?? null} saveLabel={say({ ja: 'レシピを保存する', en: 'Save recipe' })} onCancel={onCancel} onSave={() => onSave(draft)} />
    </FormDialog>
  );
}
