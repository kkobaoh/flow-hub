import { getFrom, type ServerTarget } from '../../../shared/api/serverTarget';
import { fullDateTimeOf } from '../../../shared/utils/dateTime';

/** これまでの動きの種類（画面で、種類ごとに出す・出さないを選ぶ）。 */
export type HistoryCategory = 'location' | 'manualEntry' | 'condition' | 'designation' | 'plannedSlot' | 'check' | 'shipment';

/** 種類の並び（選ぶ欄に出す順）と、その名前。 */
export const HISTORY_CATEGORIES: readonly { readonly category: HistoryCategory; readonly label: string }[] = [
  { category: 'location', label: '所在' },
  { category: 'manualEntry', label: '手入力' },
  { category: 'condition', label: '新品・中古品' },
  { category: 'designation', label: '指名' },
  { category: 'plannedSlot', label: '入れ先のスロット' },
  { category: 'check', label: '要確認' },
  { category: 'shipment', label: '出庫の頼み' },
];

/** 最初に出す種類（入れ先のスロットと要確認は、細かいので出さない）。 */
export const DEFAULT_HISTORY_CATEGORIES: readonly HistoryCategory[] = ['location', 'manualEntry', 'condition', 'designation', 'shipment'];

/** これまでの動きの所在。AGV の中は、積んだ搬送の番号で表す。 */
export type HistoryPlace =
  | { readonly kind: 'outside' }
  | { readonly kind: 'discarded'; readonly station: string }
  | { readonly kind: 'station'; readonly station: string }
  | { readonly kind: 'slot'; readonly device: string; readonly stocker: number; readonly slot: number }
  | { readonly kind: 'plate'; readonly device: string; readonly place: number }
  | { readonly kind: 'processing'; readonly device: string }
  | { readonly kind: 'handover'; readonly device: string }
  | { readonly kind: 'agv'; readonly transport: number }
  | { readonly kind: 'unknown' };

type Condition = 'new' | 'used';
type CheckReason = 'unregisteredId' | 'foundAfterLost' | 'idMismatch' | 'unhandledKind' | 'returnedAfterDiscard';

/** これまでの動きの中身。 */
export type HistoryChange =
  | { readonly kind: 'moved'; readonly from: HistoryPlace; readonly to: HistoryPlace }
  | { readonly kind: 'conditionChanged'; readonly from: Condition; readonly to: Condition }
  | { readonly kind: 'slotPlanned'; readonly device: string; readonly stocker: number; readonly slot: number }
  | { readonly kind: 'checkRaised'; readonly reason: CheckReason }
  | { readonly kind: 'checkResolved' }
  | { readonly kind: 'registered' | 'edited'; readonly operator: string; readonly variety: string; readonly condition: Condition; readonly location: HistoryPlace }
  | { readonly kind: 'deleted' | 'shipmentRequested'; readonly operator: string }
  | { readonly kind: 'corrected'; readonly operator: string; readonly variety: string; readonly condition: Condition }
  | { readonly kind: 'designated' | 'designationCanceled'; readonly operator: string; readonly device: string };

export interface HistoryEntry {
  /** 起きた日時。 */
  readonly at: Date;
  readonly category: HistoryCategory;
  readonly change: HistoryChange;
}

/** これまでの動きの1ページ（新しい順）。 */
export interface HistoryPage {
  readonly entries: readonly HistoryEntry[];
  /** これより古い記録が、まだあるか。 */
  readonly hasMore: boolean;
}

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null && !Array.isArray(value);

function text(value: unknown, what: string): string {
  if (typeof value !== 'string' || value.trim() === '') {
    throw new TypeError(`${what}がありません。`);
  }
  return value;
}

function positive(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 1) {
    throw new TypeError(`${what}が正しくありません（${String(value)}）。`);
  }
  return value;
}

function oneOf<T extends string>(value: unknown, options: readonly T[], what: string): T {
  if (typeof value !== 'string' || !(options as readonly string[]).includes(value)) {
    throw new TypeError(`${what}がわかりません（${String(value)}）。`);
  }
  return value as T;
}

const CATEGORIES = HISTORY_CATEGORIES.map((c) => c.category);
const CONDITIONS = ['new', 'used'] as const;
const REASONS = ['unregisteredId', 'foundAfterLost', 'idMismatch', 'unhandledKind', 'returnedAfterDiscard'] as const;

function parsePlace(value: unknown): HistoryPlace {
  if (!isRecord(value)) {
    throw new TypeError('所在がありません。');
  }
  const kind = oneOf(value.kind, ['outside', 'discarded', 'station', 'slot', 'plate', 'processing', 'handover', 'agv', 'unknown'] as const, '所在の種類');
  switch (kind) {
    case 'outside':
    case 'unknown':
      return { kind };
    case 'discarded':
    case 'station':
      return { kind, station: text(value.stationSerialNumber, 'ステーション') };
    case 'slot':
      return { kind, device: text(value.deviceSerialNumber, '装置'), stocker: positive(value.stocker, 'ストッカーの番号'), slot: positive(value.slot, 'スロットの番号') };
    case 'plate':
      return { kind, device: text(value.deviceSerialNumber, '装置'), place: positive(value.place, '置き場所の番号') };
    case 'processing':
    case 'handover':
      return { kind, device: text(value.deviceSerialNumber, '装置') };
    case 'agv':
      return { kind, transport: positive(value.transport, '搬送の番号') };
  }
}

function parseChange(v: Record<string, unknown>): HistoryChange {
  const kind = oneOf(
    v.kind,
    ['moved', 'conditionChanged', 'slotPlanned', 'checkRaised', 'checkResolved', 'registered', 'edited', 'deleted', 'corrected', 'designated', 'designationCanceled', 'shipmentRequested'] as const,
    'これまでの動きの中身',
  );
  switch (kind) {
    case 'moved':
      return { kind, from: parsePlace(v.from), to: parsePlace(v.to) };
    case 'conditionChanged':
      return { kind, from: oneOf(v.fromCondition, CONDITIONS, '変わる前の新品・中古品'), to: oneOf(v.condition, CONDITIONS, '新品・中古品') };
    case 'slotPlanned':
      return { kind, device: text(v.deviceSerialNumber, '装置'), stocker: positive(v.stocker, 'ストッカーの番号'), slot: positive(v.slot, 'スロットの番号') };
    case 'checkRaised':
      return { kind, reason: oneOf(v.reason, REASONS, '要確認のわけ') };
    case 'checkResolved':
      return { kind };
    case 'registered':
    case 'edited':
      return {
        kind,
        operator: text(v.operator, '操作した利用者'),
        variety: text(v.variety, '品種'),
        condition: oneOf(v.condition, CONDITIONS, '新品・中古品'),
        location: parsePlace(v.location),
      };
    case 'deleted':
    case 'shipmentRequested':
      return { kind, operator: text(v.operator, '操作した利用者') };
    case 'corrected':
      return { kind, operator: text(v.operator, '操作した利用者'), variety: text(v.variety, '品種'), condition: oneOf(v.condition, CONDITIONS, '新品・中古品') };
    case 'designated':
    case 'designationCanceled':
      return { kind, operator: text(v.operator, '操作した利用者'), device: text(v.deviceSerialNumber, '装置') };
  }
}

/** サーバーから届いたこれまでの動きを検証して、型にする。形が正しくなければ例外にする。 */
export function parseHistoryPage(value: unknown): HistoryPage {
  if (!isRecord(value) || !Array.isArray(value.entries) || typeof value.hasMore !== 'boolean') {
    throw new TypeError('これまでの動きの形が正しくありません。');
  }
  return {
    hasMore: value.hasMore,
    entries: value.entries.map((e: unknown) => {
      if (!isRecord(e)) {
        throw new TypeError('これまでの動きの1件の形が正しくありません。');
      }
      const at = new Date(text(e.at, '日時'));
      if (Number.isNaN(at.getTime())) {
        throw new TypeError(`日時が正しくありません（${String(e.at)}）。`);
      }
      return { at, category: oneOf(e.category, CATEGORIES, 'これまでの動きの種類'), change: parseChange(e) };
    }),
  };
}

/** これまでの動きを、新しいほうから skip 件読み飛ばして読む。timeoutMs を過ぎても応答がないか、形が正しくなければ failed（やり直さない）。 */
export async function loadConsumableHistory(baseUrl: ServerTarget, id: string, skip: number, timeoutMs: number): Promise<HistoryPage | 'failed'> {
  try {
    const response = await getFrom(baseUrl, `/consumables/${encodeURIComponent(id)}/history?skip=${skip}`, { signal: AbortSignal.timeout(timeoutMs) });
    if (!response.ok) {
      console.warn(`これまでの動きを読めませんでした（${response.status}）。`);
      return 'failed';
    }
    return parseHistoryPage(await response.json());
  } catch (error) {
    console.warn('これまでの動きを読めませんでした。', error);
    return 'failed';
  }
}

const conditionText: Record<Condition, string> = { new: '新品', used: '中古品' };

const reasonText: Record<CheckReason, string> = {
  unregisteredId: '登録されていない ID として入ってきた',
  foundAfterLost: '所在不明だったものが、ステーションで見つかった',
  idMismatch: '装置で ID が食い違った',
  unhandledKind: 'ステーションが扱えない種類が入った',
  returnedAfterDiscard: '廃棄したはずの ID が、ステーションに入ってきた',
};

/** 所在を、画面に出す言葉にする。 */
export function placeText(place: HistoryPlace): string {
  switch (place.kind) {
    case 'outside':
      return 'システムの外';
    case 'discarded':
      return `廃棄（${place.station}）`;
    case 'station':
      return place.station;
    case 'slot':
      return `${place.device} のストッカー${place.stocker} のスロット${place.slot}`;
    case 'plate':
      return `${place.device} の置き場所${place.place}`;
    case 'processing':
      return `${place.device} の加工部`;
    case 'handover':
      return `${place.device} の受け渡し部`;
    case 'agv':
      return `AGV（搬送 #${place.transport}）`;
    case 'unknown':
      return '所在不明';
  }
}

/** これまでの動きの1件を、画面に出す文にする。操作した利用者がいれば、文のあとに出す。 */
export function historyText(change: HistoryChange): { readonly text: string; readonly operator: string | null } {
  switch (change.kind) {
    case 'moved':
      if (change.to.kind === 'discarded') {
        return { text: `${placeText(change.from)} から排出して、廃棄した`, operator: null };
      }
      return { text: `${placeText(change.from)} から ${placeText(change.to)} へ`, operator: null };
    case 'conditionChanged':
      return { text: `${conditionText[change.from]}から${conditionText[change.to]}になった`, operator: null };
    case 'slotPlanned':
      return { text: `入れ先を ${change.device} のストッカー${change.stocker} のスロット${change.slot} に決めた`, operator: null };
    case 'checkRaised':
      return { text: `要確認になった（${reasonText[change.reason]}）`, operator: null };
    case 'checkResolved':
      return { text: '要確認が解けた', operator: null };
    case 'registered':
      return { text: `手入力で登録した（${change.variety}、${conditionText[change.condition]}、${placeText(change.location)}）`, operator: change.operator };
    case 'edited':
      return { text: `手入力で直した（${change.variety}、${conditionText[change.condition]}、${placeText(change.location)}）`, operator: change.operator };
    case 'deleted':
      return { text: '手入力で記録を消した', operator: change.operator };
    case 'corrected':
      return { text: `ステーションで直した（${change.variety}、${conditionText[change.condition]}）`, operator: change.operator };
    case 'designated':
      return { text: `${change.device} に指名した`, operator: change.operator };
    case 'designationCanceled':
      return { text: `${change.device} への指名を取り消した`, operator: change.operator };
    case 'shipmentRequested':
      return { text: '出庫を頼んだ', operator: change.operator };
  }
}

const STORAGE_KEY = 'flowhub.consumableHistory.categories';

/** 出す種類を、ブラウザーの置き場から読む。置き場が使えないか、まだ選んでいなければ、最初に出す種類。 */
export function readHistoryCategories(storage: Storage | null): readonly HistoryCategory[] {
  try {
    const saved: unknown = JSON.parse(storage?.getItem(STORAGE_KEY) ?? 'null');
    return Array.isArray(saved) ? CATEGORIES.filter((c) => saved.includes(c)) : DEFAULT_HISTORY_CATEGORIES;
  } catch {
    return DEFAULT_HISTORY_CATEGORIES;
  }
}

/** 出す種類を、ブラウザーの置き場に残す（置き場が使えなければ、残さない）。 */
export function writeHistoryCategories(storage: Storage | null, categories: readonly HistoryCategory[]): void {
  try {
    storage?.setItem(STORAGE_KEY, JSON.stringify(categories));
  } catch {
    // 置き場が使えないときは、このブラウザーで覚えないだけ（表示は選んだとおりにする）
  }
}

/** これまでの動きの日時：「2026/11/18 09:05」（このブラウザーの時刻で）。 */
export function historyTime(at: Date): string {
  return fullDateTimeOf(at);
}
