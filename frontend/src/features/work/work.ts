import { isPositiveWholeNumber, isWholeNumber } from '../../shared/utils/numberInput';
import type { CorrectedPlace, CorrectedPlaceOnly } from './api/worksSnapshot';

/** 入力の画面に入れたものを読んだ結果。送れる値か、まだ送れないわけ（保存のボタンのそばに出す文）。 */
export type WorkInput<T> = { readonly kind: 'ready'; readonly value: T } | { readonly kind: 'problem'; readonly text: string };

const ready = <T>(value: T): WorkInput<T> => ({ kind: 'ready', value });
const problem = (text: string): WorkInput<never> => ({ kind: 'problem', text });

/** 優先度の欄を読む。空なら順位なし（null）。 */
export function readPriority(text: string): WorkInput<number | null> {
  if (text.trim() === '') {
    return ready(null);
  }
  return isPositiveWholeNumber(text) ? ready(Number(text)) : problem('優先度は、1 以上の整数で入れてください（空なら順位なし）。');
}

/** 入庫したワークへの指定（レシピ、サイズ、優先度）。 */
export interface Designation {
  readonly recipe: string;
  readonly size: string;
  readonly priority: number | null;
}

/** 入庫の指定の入力を読む。選んでいない欄は空の文字。 */
export function readDesignation(recipe: string, size: string, priorityText: string): WorkInput<Designation> {
  if (recipe === '') {
    return problem('レシピを選んでください。');
  }
  if (size === '') {
    return problem('サイズを選んでください。');
  }
  const priority = readPriority(priorityText);
  return priority.kind === 'ready' ? ready({ recipe, size, priority: priority.value }) : priority;
}

/** 所在を直すときに選ぶ、所在の種類（インテグレーテッド。加工の段階も選ぶ）。 */
export const PLACE_KINDS = ['ローダーの上', '装置の上で加工中', '装置の上で加工が終わった'] as const;

/** 所在を直すときに選ぶ、所在の種類（ワークの搬送が上位と連携しているとき。レシピを持たないので、加工の段階は選ばない）。 */
export const PLACE_ONLY_KINDS = ['ローダーの上', '装置の上'] as const;

/** 所在の種類から、続けて選ぶ相手（ローダーか装置）。どちらの種類の一覧でも、先頭がローダー。 */
export function placeTargetName(kind: string): 'ローダー' | '装置' {
  return kind === PLACE_KINDS[0] ? 'ローダー' : '装置';
}

/** 所在の種類と相手を選んだか。まだなら、そのわけ。 */
function placeProblem(kind: string, target: string): string | null {
  if (kind === '') {
    return '所在の種類を選んでください。';
  }
  return target === '' ? `${placeTargetName(kind)}を選んでください。` : null;
}

/** 直した所在と、終わった工程の数。 */
export interface CorrectedLocation {
  readonly place: CorrectedPlace;
  readonly completedSteps: number;
}

/** 所在を直す入力を読む。totalSteps は、レシピの工程の数。レシピと合うかは、サーバーが確かめる。 */
export function readLocation(kind: string, target: string, stepsText: string, totalSteps: number): WorkInput<CorrectedLocation> {
  const unchosen = placeProblem(kind, target);
  if (unchosen !== null) {
    return problem(unchosen);
  }
  if (!isWholeNumber(stepsText) || Number(stepsText) > totalSteps) {
    return problem(`終わった工程の数は、0 から ${totalSteps} までの整数で入れてください。`);
  }
  const place: CorrectedPlace =
    placeTargetName(kind) === 'ローダー'
      ? { kind: 'loader', loader: target }
      : { kind: 'device', device: target, phase: kind === PLACE_KINDS[1] ? 'processing' : 'finished' };
  return ready({ place, completedSteps: Number(stepsText) });
}

/** 所在だけを直す入力を読む（ワークの搬送が上位と連携しているとき）。 */
export function readPlaceOnly(kind: string, target: string): WorkInput<CorrectedPlaceOnly> {
  const unchosen = placeProblem(kind, target);
  return unchosen === null ? ready({ kind: placeTargetName(kind) === 'ローダー' ? 'loader' : 'device', serialNumber: target }) : problem(unchosen);
}

/** 本当の ID の入力を読む（前後の空白は除く）。existing は、今あるワークの ID。 */
export function readWorkId(text: string, existing: readonly string[]): WorkInput<string> {
  const id = text.trim();
  if (id === '') {
    return problem('本当の ID を入れてください。');
  }
  return existing.includes(id) ? problem(`${id} のワークが、もうあります。`) : ready(id);
}
