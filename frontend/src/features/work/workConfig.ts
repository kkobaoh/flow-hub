import { say, sayEach } from '../../shared/i18n/language';
import { listSeparator } from '../../shared/i18n/language';
import { oneOf } from '../../shared/api/wire';
import { isPositiveWholeNumber } from '../../shared/utils/numberInput';
import { kindMissingProblem, nameProblem, type DeviceConfig } from '../tool/config';

/** ワークの形（framed：フレームに載っている、bare：そのまま）。 */
export type WorkForm = 'framed' | 'bare';

export const WORK_FORMS: readonly (readonly [WorkForm, string])[] = sayEach([
  ['framed', { ja: 'フレームに載っている', en: 'On a frame' }],
  ['bare', { ja: 'そのまま', en: 'Bare' }],
]);

/** 画面に出す、ワークの形の名前。 */
export function workFormName(form: WorkForm): string {
  return WORK_FORMS.find(([f]) => f === form)?.[1] ?? form;
}

/** サーバーから届いた、ワークの形を読む。知らない値は例外にする。 */
export const readWorkForm = (value: unknown, what: string): WorkForm => oneOf(value, ['framed', 'bare'], what);

/** 装置のワークの設定。これがある装置が、ワークを扱う装置。 */
export interface DeviceWorkSetting {
  readonly device: string;
  readonly input: WorkForm;
  readonly output: WorkForm;
  /** 同時に持てるワークの数（1 以上）。 */
  readonly capacity: number;
}

/** 入れている途中の、装置のワークの設定（形は、まだ選んでいなければ空）。 */
export interface DeviceWorkDraft {
  readonly input: WorkForm | '';
  readonly output: WorkForm | '';
  readonly capacity: string;
}

/** ローダー。setting が null なら、登録だけがあって設定がない（設定し直すか消す）。 */
export interface LoaderConfig {
  readonly id: string;
  readonly panel: string;
  /** ローダーの種類（表示と記録のためのもの）。 */
  readonly kind: string;
  readonly setting: { readonly input: WorkForm; readonly output: WorkForm; readonly capacity: number } | null;
}

/** 保存するローダー。 */
export interface LoaderToSave {
  readonly id: string;
  readonly panel: string;
  /** ローダーの種類（空なら、加えるときはシリアルナンバーの先頭の2文字、変えるときは今のまま）。 */
  readonly kind: string;
  readonly input: WorkForm;
  readonly output: WorkForm;
  readonly capacity: number;
}

/** 入れている途中のローダー（形は、まだ選んでいなければ空）。 */
export interface LoaderDraft {
  readonly id: string;
  readonly panel: string;
  readonly kind: string;
  readonly input: WorkForm | '';
  readonly output: WorkForm | '';
  readonly capacity: string;
}

/** ローダーを保存できない理由。加えるときは、シリアルナンバーが空でなく、ほかと重ならないこと。 */
export function loaderProblem(draft: LoaderDraft, existing: readonly string[], adding: boolean): string | null {
  return (
    (adding ? nameProblem(draft.id, say({ ja: 'ローダーのシリアルナンバー', en: 'loader serial number' }), existing, null) : null) ??
    (draft.panel === '' ? say({ ja: '受け渡しパネルを選んでください。', en: 'Choose a transfer panel.' }) : null) ??
    (adding ? kindMissingProblem(say({ ja: 'ローダーの種類', en: 'loader type' }), draft.kind, draft.id) : null) ??
    (draft.input === '' ? say({ ja: '入庫する形を選んでください。', en: 'Choose the receiving shape.' }) : null) ??
    (draft.output === '' ? say({ ja: '出庫する形を選んでください。', en: 'Choose the shipping shape.' }) : null) ??
    (isPositiveWholeNumber(draft.capacity) ? null : say({ ja: '置ける数を、1 以上の整数で入れてください。', en: 'Enter a whole number of 1 or more for the capacity.' }))
  );
}

/** レシピの工程に指定した装置と、デバイスデータの名前。 */
export interface RecipeStepDevice {
  readonly device: string;
  readonly data: string;
}

/** レシピ（工程の順。工程は、装置とデバイスデータの名前の組を1つ以上）。 */
export interface RecipeConfig {
  readonly id: string;
  readonly steps: readonly (readonly RecipeStepDevice[])[];
}

/**
 * レシピを保存できない理由（なければ空）。形の誤り（名前、工程、装置、デバイスデータの名前）を先に、
 * そのあと、サーバーと同じ決まり（ワークを扱わない装置、装置の種類のずれ、前後の工程の形のつながり）を、工程の順に出す。
 */
export function recipeProblems(
  draft: RecipeConfig,
  existing: readonly string[],
  adding: boolean,
  settings: readonly DeviceWorkSetting[],
  devices: readonly DeviceConfig[],
): readonly string[] {
  const named = adding ? nameProblem(draft.id, say({ ja: 'レシピの名前', en: 'recipe name' }), existing, null) : null;
  if (named !== null) {
    return [named];
  }
  if (draft.steps.length === 0) {
    return [say({ ja: '工程を1つ以上入れてください。', en: 'Enter at least one step.' })];
  }
  const shape = draft.steps.flatMap((step, i) => {
    const n = i + 1;
    if (step.length === 0) {
      return [say({ ja: `工程${n}：装置を1台以上選んでください。`, en: `Step ${n}: choose at least one device.` })];
    }
    return [
      ...step.filter((d) => d.device === '').map(() => say({ ja: `工程${n}：装置を選んでください。`, en: `Step ${n}: choose a device.` })),
      ...step.filter((d) => d.device !== '' && d.data.trim() === '').map((d) => say({ ja: `工程${n}：${d.device} のデバイスデータの名前を入れてください。`, en: `Step ${n}: enter the device data name for ${d.device}.` })),
      ...[...new Set(step.map((d) => d.device).filter((d, j, all) => d !== '' && all.indexOf(d) !== j))].map((d) => say({ ja: `工程${n}：${d} を2回並べています。`, en: `Step ${n}: ${d} is listed twice.` })),
    ];
  });
  if (shape.length > 0) {
    return shape;
  }
  const settingOf = (device: string) => settings.find((s) => s.device === device);
  const kindOf = (device: string) => devices.find((d) => d.id === device)?.kind ?? '';
  return draft.steps.flatMap((step, i) => {
    const n = i + 1;
    const ids = step.map((d) => d.device);
    const kinds = [...new Set(ids.map(kindOf))];
    const disconnected =
      i === 0
        ? []
        : draft.steps[i - 1]!.flatMap((from) =>
            ids.flatMap((to) => {
              const before = settingOf(from.device);
              const after = settingOf(to);
              return before !== undefined && after !== undefined && before.output !== after.input
                ? [say({ ja: `工程${n}：${from.device} が出す形（${workFormName(before.output)}）と、${to} が受け取る形（${workFormName(after.input)}）が合いません。`, en: `Step ${n}: the output shape of ${from.device} (${workFormName(before.output)}) does not match the input shape of ${to} (${workFormName(after.input)}).` })]
                : [];
            }),
          );
    return [
      ...ids.filter((d) => settingOf(d) === undefined).map((d) => say({ ja: `工程${n}：${d} は、ワークを扱う装置ではありません（装置のワークのタブで決めてください）。`, en: `Step ${n}: ${d} is not a device that handles workpieces (set it up on the device workpieces tab).` })),
      ...(kinds.length > 1 ? [say({ ja: `工程${n}：装置の種類がそろっていません（${kinds.join(listSeparator())}）。`, en: `Step ${n}: the device types do not match (${kinds.join(listSeparator())}).` })] : []),
      ...disconnected,
    ];
  });
}

/** 装置のワークの設定を保存できない理由（形は既定の値を置かず、必ず選ぶ）。 */
export function deviceWorkProblem(draft: DeviceWorkDraft): string | null {
  if (draft.input === '') {
    return say({ ja: '受け取る形を選んでください。', en: 'Choose the input shape.' });
  }
  if (draft.output === '') {
    return say({ ja: '出す形を選んでください。', en: 'Choose the output shape.' });
  }
  return isPositiveWholeNumber(draft.capacity) ? null : say({ ja: '持てる数を、1 以上の整数で入れてください。', en: 'Enter a whole number of 1 or more for the capacity.' });
}
