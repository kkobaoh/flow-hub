import { say } from '../../shared/i18n/language';
import { offlineText } from '../../shared/utils/sendBlocked';
import type { EquipmentId } from './equipment';
import type { PanelId } from '../routing/model';
import type { SavedPlace } from './api/consumableCommands';
import type { Permissions } from '../auth/permissions';
import { isPositiveWholeNumber, isWholeNumber } from '../../shared/utils/numberInput';

/** 装置の中にある1個の消耗品。tone は、回収を頼んだもの（collect）や、食い違いでふさいでいるもの（blocked）を目立たせるため。 */
export interface HeldConsumable {
  /** 消耗品の ID（わからないときは null）。 */
  readonly id: string | null;
  readonly variety: string;
  /** 状態の文（新品、中古品・回収を頼んだ など）。 */
  readonly note: string;
  readonly tone: 'normal' | 'collect' | 'blocked';
}

/** スロットの中身。空きか、消耗品がある（届ける途中や、取り込み中の元のスロットは、空きとして出す。docs/screens.md）。 */
export type SlotContent = { readonly kind: 'empty' } | { readonly kind: 'held'; readonly consumable: HeldConsumable };

export interface Slot {
  readonly number: number;
  readonly content: SlotContent;
}

/** プレートの置き場所1つ。tone は様子の文の色（ok：使っている、quiet：待っている・空き、attention：回収する）。 */
export interface PlatePlaceBox {
  readonly number: number;
  /** 置いてあるプレートの種類（置いていなければ null）。 */
  readonly plateType: string | null;
  /** 載っている消耗品。 */
  readonly items: readonly HeldConsumable[];
  /** 様子の文（プレートがある、ステーションに頼んでいる、回収する途中 など）。 */
  readonly state: string;
  readonly tone: 'ok' | 'quiet' | 'attention';
  /** 「確かめてください」（届けるプレートが所在不明になった。人が確かめたことにするまで、プレートを頼まない）。そうでなければ付けない。 */
  readonly needsCheck?: true;
}

/** ストッカー。スロットがあるものと、プレートに載せたまま置くもの（置き場所ごと）。 */
export type Stocker =
  | { readonly name: string; readonly layout: 'slots'; readonly slots: readonly Slot[] }
  | { readonly name: string; readonly layout: 'plate'; readonly places: readonly PlatePlaceBox[] };

/** 品種ごとの設定と様子。status はサーバーの判断（足りている、足りない、設定より多い、設定にない）。 */
export interface SettingRow {
  readonly variety: string;
  /** 設定の個数（設定にない品種は 0）。 */
  readonly target: number;
  /** ある新品（届ける途中を含む）。 */
  readonly have: number;
  /** 装置ごとの優先度（生産を止めないための順位。1 が一番先。設定していなければ null）。 */
  readonly priority: number | null;
  readonly status: 'enough' | 'short' | 'excess' | 'notInSetting';
}

/** 装置とストッカーの画面に出す、1台の装置の中。 */
export interface DeviceInside {
  readonly id: EquipmentId;
  /** 受け渡しパネル。 */
  readonly panel: PanelId;
  /** 加工部にあるもの。 */
  readonly processing: readonly HeldConsumable[];
  readonly stockers: readonly Stocker[];
  /** 受け渡し部にあるもの。 */
  readonly handover: readonly HeldConsumable[];
  readonly setting: readonly SettingRow[];
  /** プレートの置き場所ごとの設定と様子（番号の順。置き場所のない装置は空）。 */
  readonly places: readonly PlaceSettingRow[];
}

/** 置き場所1つの設定（載せる品種と個数、装置ごとの優先度）と、いまの様子。 */
export interface PlaceSettingRow {
  readonly number: number;
  readonly counts: readonly { readonly variety: string; readonly count: number }[];
  readonly priority: number | null;
  readonly state: string;
  readonly tone: PlatePlaceBox['tone'];
  /** 「確かめてください」か（そうでなければ付けない）。 */
  readonly needsCheck?: true;
}

/** 編集中の置き場所1つの設定（個数と優先度は、入力のままの文字。優先度は空なら設定しない）。 */
export interface PlaceDraft {
  readonly number: number;
  readonly lines: readonly { readonly variety: string; readonly count: string }[];
  readonly priority: string;
}

/** 編集中の設定の1行（個数と優先度は、入力のままの文字。優先度は空なら設定しない）。 */
export interface DraftRow {
  readonly variety: string;
  readonly target: string;
  readonly priority: string;
}

export interface SavedRow {
  readonly variety: string;
  readonly target: number;
  /** 装置ごとの優先度（設定しなければ null）。 */
  readonly priority: number | null;
}

/** 置き場所の「確かめてください」を確かめたことにするのを、押せない理由（押せるなら null）。パーミッションは要確認の消耗品の修正と同じ（2026-12-11 に決定）。 */
export function placeCheckBlockedReason(permissions: Permissions, offline: boolean): string | null {
  if (!permissions.has('consumableCorrect')) {
    return say({ ja: '確かめたことにするには、要確認の消耗品の修正の操作権限が必要です。', en: 'Marking a place as checked requires permission to correct consumables that need checking.' });
  }
  return offline ? offlineText(say({ ja: '確かめたことにできません', en: 'places cannot be marked as checked' })) : null;
}

/** 品種ごとの設定で置ける個数の上限（すべてのスロットの数）。プレートの置き場所は、置き場所ごとの設定で決めるので数えない。 */
export function slotCapacity(device: DeviceInside): number {
  return device.stockers.reduce((total, s) => total + (s.layout === 'slots' ? s.slots.length : 0), 0);
}

/** 優先度の入力が正しいか（空か、1 以上の整数）。 */
const priorityOk = (text: string) => text.trim() === '' || isPositiveWholeNumber(text);

/** 設定を保存できない理由（保存できるなら null）。個数は 0 以上の整数で、合計はスロットの数まで。優先度は空か 1 以上の整数。 */
export function settingProblem(draft: readonly DraftRow[], capacity: number | null): string | null {
  const bad = draft.find((r) => !isWholeNumber(r.target));
  if (bad) {
    return say({ ja: `${bad.variety} の個数を、0 以上の整数で入れてください。`, en: `Enter a whole number of 0 or more for the count of ${bad.variety}.` });
  }
  const badPriority = draft.find((r) => !priorityOk(r.priority));
  if (badPriority) {
    return say({ ja: `${badPriority.variety} の優先度は、空か 1 以上の整数で入れてください。`, en: `For the priority of ${badPriority.variety}, enter a whole number of 1 or more, or leave it empty.` });
  }
  const total = draft.reduce((sum, r) => sum + Number(r.target), 0);
  if (capacity !== null && total > capacity) {
    return say({ ja: `合計 ${total}個が、スロットの数（${capacity}）を超えています。`, en: `The total of ${total} exceeds the number of slots (${capacity}).` });
  }
  return null;
}

/** 保存する設定。0個の品種は、設定から外す。優先度は空なら null。 */
export function toSaved(draft: readonly DraftRow[]): SavedRow[] {
  return draft
    .map((r) => ({ variety: r.variety, target: Number(r.target), priority: r.priority.trim() === '' ? null : Number(r.priority) }))
    .filter((r) => r.target > 0);
}

/** 編集を始めるときの下書き（いま設定にある品種だけ。優先度は、なければ空）。 */
export function draftOf(setting: readonly SettingRow[]): DraftRow[] {
  return setting.filter((r) => r.target > 0).map((r) => ({ variety: r.variety, target: String(r.target), priority: r.priority === null ? '' : String(r.priority) }));
}

/** 置き場所ごとの設定の編集を始めるときの下書き。 */
export function placeDraftOf(places: readonly PlaceSettingRow[]): PlaceDraft[] {
  return places.map((p) => ({ number: p.number, lines: p.counts.map((c) => ({ variety: c.variety, count: String(c.count) })), priority: p.priority === null ? '' : String(p.priority) }));
}

/** 置き場所ごとの設定を保存できない理由（保存できるなら null）。個数は 1 以上の整数、優先度は空か 1 以上の整数。1枚に載る個数などは、サーバーが確かめる。 */
export function placeProblem(drafts: readonly PlaceDraft[]): string | null {
  for (const p of drafts) {
    const bad = p.lines.find((l) => !isPositiveWholeNumber(l.count));
    if (bad) {
      return say({ ja: `置き場所${p.number} の ${bad.variety} の個数を、1 以上の整数で入れてください。`, en: `Enter a whole number of 1 or more for the count of ${bad.variety} at place ${p.number}.` });
    }
    if (!priorityOk(p.priority)) {
      return say({ ja: `置き場所${p.number} の優先度は、空か 1 以上の整数で入れてください。`, en: `For the priority of place ${p.number}, enter a whole number of 1 or more, or leave it empty.` });
    }
  }
  return null;
}

/** 保存する置き場所ごとの設定。品種のない置き場所は、設定を外すので送らない。 */
export function toSavedPlaces(drafts: readonly PlaceDraft[]): SavedPlace[] {
  return drafts
    .filter((p) => p.lines.length > 0)
    .map((p) => ({ place: p.number, priority: p.priority.trim() === '' ? null : Number(p.priority), counts: p.lines.map((l) => ({ variety: l.variety, count: Number(l.count) })) }));
}
