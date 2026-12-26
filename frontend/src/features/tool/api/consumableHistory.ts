import { conditionLabel, type Condition } from '../station';
import { say, sayEach } from '../../../shared/i18n/language';
import { CHECK_REASONS, type CheckReason } from '../checkReasons';
import { slotName } from '../placeNames';
import { getParsed, type ServerTarget } from '../../../shared/api/serverTarget';
import { assertRecord, date, isRecord, oneOf, positive, text } from '../../../shared/api/wire';

/** これまでの動きの種類（画面で、種類ごとに出す・出さないを選ぶ）。 */
export type HistoryCategory = 'location' | 'manualEntry' | 'condition' | 'designation' | 'plannedSlot' | 'check' | 'shipment';

/** 種類の並び（選ぶ欄に出す順）と、その名前。 */
export const HISTORY_CATEGORIES: readonly { readonly category: HistoryCategory; readonly label: string }[] = sayEach([
  { category: 'location', label: { ja: '所在', en: 'Location' } },
  { category: 'manualEntry', label: { ja: '手入力', en: 'Manual entry' } },
  { category: 'condition', label: { ja: '新品・中古品', en: 'New or used' } },
  { category: 'designation', label: { ja: '指名', en: 'Designation' } },
  { category: 'plannedSlot', label: { ja: '入れ先のスロット', en: 'Assigned slot' } },
  { category: 'check', label: { ja: '要確認', en: 'Needs checking' } },
  { category: 'shipment', label: { ja: '出庫の頼み', en: 'Shipment request' } },
]);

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


/** これまでの動きの中身。 */
export type HistoryChange =
  | { readonly kind: 'moved'; readonly from: HistoryPlace; readonly to: HistoryPlace }
  | { readonly kind: 'conditionChanged'; readonly from: Condition; readonly to: Condition }
  | { readonly kind: 'slotPlanned'; readonly device: string; readonly stocker: number; readonly slot: number }
  | { readonly kind: 'checkRaised'; readonly reason: CheckReason }
  | { readonly kind: 'checkResolved' }
  | { readonly kind: 'registered' | 'edited'; readonly operator: string; readonly variety: string; readonly condition: Condition; readonly location: HistoryPlace }
  | { readonly kind: 'deleted' | 'shipmentRequested' | 'shipmentCanceled'; readonly operator: string }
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

const CATEGORIES = HISTORY_CATEGORIES.map((c) => c.category);
const CONDITIONS = ['new', 'used'] as const;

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
    ['moved', 'conditionChanged', 'slotPlanned', 'checkRaised', 'checkResolved', 'registered', 'edited', 'deleted', 'corrected', 'designated', 'designationCanceled', 'shipmentRequested', 'shipmentCanceled'] as const,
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
      return { kind, reason: oneOf(v.reason, CHECK_REASONS, '要確認のわけ') };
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
    case 'shipmentCanceled':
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
      assertRecord(e, 'これまでの動きの1件');
      const at = date(e.at, '日時');
      return { at, category: oneOf(e.category, CATEGORIES, 'これまでの動きの種類'), change: parseChange(e) };
    }),
  };
}

/** これまでの動きを、新しいほうから skip 件読み飛ばして読む。timeoutMs を過ぎても応答がないか、形が正しくなければ failed（やり直さない）。 */
export function loadConsumableHistory(baseUrl: ServerTarget, id: string, skip: number, timeoutMs: number): Promise<HistoryPage | 'failed'> {
  return getParsed(baseUrl, `/consumables/${encodeURIComponent(id)}/history?skip=${skip}`, timeoutMs, parseHistoryPage, 'これまでの動き');
}


const reasonText: Record<CheckReason, string> = sayEach({
  unregisteredId: { ja: '登録されていない ID として入ってきた', en: 'it arrived with an unregistered ID' },
  foundAfterLost: { ja: '所在不明だったものが、ステーションで見つかった', en: 'its location was unknown and it was found at a station' },
  idMismatch: { ja: '装置で ID が食い違った', en: 'its ID did not match at the device' },
  unhandledKind: { ja: 'ステーションが扱えない種類が入った', en: 'a type the station does not handle was put in' },
  returnedAfterDiscard: { ja: '廃棄したはずの ID が、ステーションに入ってきた', en: 'an ID that had been discarded arrived at a station' },
});

/** 所在を、画面に出す言葉にする。 */
export function placeText(place: HistoryPlace): string {
  switch (place.kind) {
    case 'outside':
      return say({ ja: 'システムの外', en: 'Outside the system' });
    case 'discarded':
      return say({ ja: `廃棄（${place.station}）`, en: `Discarded (${place.station})` });
    case 'station':
      return place.station;
    case 'slot':
      return say({ ja: `${place.device} の${slotName(place.stocker, place.slot)}`, en: `${place.device} ${slotName(place.stocker, place.slot)}` });
    case 'plate':
      return say({ ja: `${place.device} の置き場所${place.place}`, en: `${place.device} place ${place.place}` });
    case 'processing':
      return say({ ja: `${place.device} の加工部`, en: `${place.device} processing section` });
    case 'handover':
      return say({ ja: `${place.device} の受け渡し部`, en: `${place.device} transfer section` });
    case 'agv':
      return say({ ja: `AGV（搬送 #${place.transport}）`, en: `AGV (transport #${place.transport})` });
    case 'unknown':
      return say({ ja: '所在不明', en: 'Unknown' });
  }
}

/** これまでの動きの1件を、画面に出す文にする。操作した利用者がいれば、文のあとに出す。 */
export function historyText(change: HistoryChange): { readonly text: string; readonly operator: string | null } {
  switch (change.kind) {
    case 'moved':
      if (change.to.kind === 'discarded') {
        return { text: say({ ja: `${placeText(change.from)} から排出して、廃棄した`, en: `Removed from ${placeText(change.from)} and discarded` }), operator: null };
      }
      return { text: say({ ja: `${placeText(change.from)} から ${placeText(change.to)} へ`, en: `${placeText(change.from)} to ${placeText(change.to)}` }), operator: null };
    case 'conditionChanged':
      return { text: say({ ja: `${conditionLabel[change.from]}から${conditionLabel[change.to]}になった`, en: `Changed from ${conditionLabel[change.from]} to ${conditionLabel[change.to]}` }), operator: null };
    case 'slotPlanned':
      return { text: say({ ja: `入れ先を ${change.device} の${slotName(change.stocker, change.slot)} に決めた`, en: `Assigned to ${change.device} ${slotName(change.stocker, change.slot)}` }), operator: null };
    case 'checkRaised':
      return { text: say({ ja: `要確認になった（${reasonText[change.reason]}）`, en: `Marked as needing a check (${reasonText[change.reason]})` }), operator: null };
    case 'checkResolved':
      return { text: say({ ja: '要確認が解けた', en: 'No longer needs checking' }), operator: null };
    case 'registered':
      return { text: say({ ja: `手入力で登録した（${change.variety}、${conditionLabel[change.condition]}、${placeText(change.location)}）`, en: `Registered manually (${change.variety}, ${conditionLabel[change.condition]}, ${placeText(change.location)})` }), operator: change.operator };
    case 'edited':
      return { text: say({ ja: `手入力で直した（${change.variety}、${conditionLabel[change.condition]}、${placeText(change.location)}）`, en: `Corrected manually (${change.variety}, ${conditionLabel[change.condition]}, ${placeText(change.location)})` }), operator: change.operator };
    case 'deleted':
      return { text: say({ ja: '手入力で記録を消した', en: 'Record deleted manually' }), operator: change.operator };
    case 'corrected':
      return { text: say({ ja: `ステーションで直した（${change.variety}、${conditionLabel[change.condition]}）`, en: `Corrected at a station (${change.variety}, ${conditionLabel[change.condition]})` }), operator: change.operator };
    case 'designated':
      return { text: say({ ja: `${change.device} に指名した`, en: `Designated for ${change.device}` }), operator: change.operator };
    case 'designationCanceled':
      return { text: say({ ja: `${change.device} への指名を取り消した`, en: `Designation for ${change.device} canceled` }), operator: change.operator };
    case 'shipmentRequested':
      return { text: say({ ja: '出庫を頼んだ', en: 'Shipment requested' }), operator: change.operator };
    case 'shipmentCanceled':
      return { text: say({ ja: '出庫の頼みを取り消した', en: 'Shipment request canceled' }), operator: change.operator };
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
