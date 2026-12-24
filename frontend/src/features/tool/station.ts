import { needsPermission, offlineText } from '../../shared/utils/sendBlocked';
import type { EquipmentId } from './equipment';
import type { PanelId } from '../routing/model';
import { byIdNumber } from '../../shared/utils/listing';
import type { Permissions } from '../auth/permissions';

export type Condition = '新品' | '中古品';

/** ステーションにある消耗品の状態。 */
export type StationItemState =
  | { readonly kind: 'available' }
  /** 届ける予約が付いている。device は届け先の装置。 */
  | { readonly kind: 'reserved'; readonly device: string }
  | { readonly kind: 'nominated'; readonly device: string }
  /** 要確認。reason は、要確認になったわけ（画面に出す文）。 */
  | { readonly kind: 'needsCheck'; readonly reason: string; /** 要確認のまま、出庫も頼んである。 */ readonly shipmentRequested?: boolean }
  | { readonly kind: 'shipping' }
  /** 届けない中古品。 */
  | { readonly kind: 'notDeliverable' };

export interface StationItem {
  readonly id: string;
  /** 品種（わからないときは null）。 */
  readonly variety: string | null;
  readonly condition: Condition | null;
  readonly receivedAt: Date;
  readonly state: StationItemState;
}

/** 品種ごとの数。 */
export interface StockSummary {
  readonly variety: string;
  /** 届けられる新品。 */
  readonly available: number;
  /** 届ける予約が付いている数。 */
  readonly reserved: number;
  /** 補充を頼んで、まだ入っていない数。 */
  readonly replenishWaiting: number;
}

/** ステーションに頼んでいるプレート1枚（画面に出す形）。tone は様子の文の色。note は、様子に添える説明（なければ null）。 */
export interface StationPlateRow {
  readonly request: number;
  readonly requestedAt: Date;
  /** 届け先（BB0001 の置き場所1 など）。 */
  readonly to: string;
  /** 載せる品種と個数（DB-1 2個、DB-2 1個 など）。 */
  readonly contents: string;
  readonly state: string;
  readonly tone: 'ok' | 'quiet' | 'attention';
  readonly note: string | null;
}

export interface StationInventory {
  readonly id: EquipmentId;
  readonly panel: PanelId;
  readonly summary: readonly StockSummary[];
  readonly items: readonly StationItem[];
  /** プレートの種類ごとの空のプレートの枚数（ステーションが知らせてきた枚数）。 */
  readonly emptyPlates: readonly { readonly plateType: string; readonly count: number }[];
  /** このステーションに頼んでいるプレート（頼んだ順）。 */
  readonly plateRequests: readonly StationPlateRow[];
}

/** 直した内容。 */
export interface Fix {
  readonly variety: string;
  readonly condition: Condition | null;
}

/** 並べ方：要確認を上にし、それぞれの中と残りは ID の順（docs/screens.md）。 */
export function sortStationItems(items: readonly StationItem[]): StationItem[] {
  const check = (i: StationItem) => Number(i.state.kind === 'needsCheck');
  return [...items].sort((a, b) => check(b) - check(a) || byIdNumber(a.id, b.id));
}

/** 出庫を頼んで、まだ出ていないか（要確認のまま頼んだものも）。 */
export function isShipmentRequested(item: StationItem): boolean {
  return item.state.kind === 'shipping' || (item.state.kind === 'needsCheck' && item.state.shipmentRequested === true);
}

export function stateLabel(state: StationItemState): string {
  switch (state.kind) {
    case 'available':
      return '届けられる';
    case 'reserved':
      return `届ける予約あり（${state.device} へ）`;
    case 'nominated':
      return `指名あり（${state.device}）`;
    case 'needsCheck':
      return state.shipmentRequested === true ? '要確認（出庫を頼んだ）' : '要確認';
    case 'shipping':
      return '出庫を頼んだ';
    case 'notDeliverable':
      return '届けない（中古品）';
    default:
      throw new Error(`知らない状態です: ${JSON.stringify(state satisfies never)}`);
  }
}

/**
 * 出庫を押せない理由（押せるなら null）。出庫を頼んだものは出せない。
 * 届ける搬送に AGV を割り当て済みかは画面ではわからないので、送ってサーバーが断ったら知らせる。
 */
export function shipBlockedReason(item: StationItem, permissions: Permissions): string | null {
  if (!permissions.has('consumableShip')) {
    return needsPermission('出庫');
  }
  if (isShipmentRequested(item)) {
    return '出庫を頼んでいます。';
  }
  return null;
}

/** 出庫の頼みを取り消すのを、押せない理由（押せるなら null）。パーミッションは出庫と同じ。 */
export function cancelShipmentBlockedReason(permissions: Permissions, offline: boolean): string | null {
  if (!permissions.has('consumableShip')) {
    return needsPermission('出庫の頼みを取り消す');
  }
  return offline ? offlineText('出庫の頼みを取り消せません') : null;
}

/** 要確認の消耗品を直すのを、押せない理由（押せるなら null）。 */
export function fixBlockedReason(permissions: Permissions): string | null {
  return permissions.has('consumableCorrect') ? null : needsPermission('要確認の消耗品を直す');
}

/** 補充の待ちを 0 に戻すのを、押せない理由（押せるなら null）。 */
export function replenishmentResetBlockedReason(permissions: Permissions, offline: boolean): string | null {
  if (!permissions.has('replenishmentWaitCancel')) {
    return needsPermission('補充の待ちを 0 に戻す');
  }
  return offline ? offlineText('補充の待ちを 0 に戻せません') : null;
}

/** 出庫の確かめる画面に出す文。 */
export function shipNote(item: StationItem): string {
  const base = 'ステーションに取り出しを頼みます。出たら、記録から消します。';
  switch (item.state.kind) {
    case 'reserved':
      return `届ける予約（${item.state.device} へ）を解いて出します。届ける搬送に AGV を割り当て済みなら、出庫できません。${base}`;
    case 'nominated':
      return `指名（${item.state.device}）を外して出します。${base}`;
    default:
      return base;
  }
}

/** 直すのを保存できない理由（保存できるなら null）。品種と、新品か中古品かを、どちらも選ぶ。 */
export function fixProblem(fix: Fix): string | null {
  if (fix.variety === '' && fix.condition === null) {
    return '品種と、新品か中古品かを選んでください。';
  }
  if (fix.variety === '') {
    return '品種を選んでください。';
  }
  if (fix.condition === null) {
    return '新品か中古品かを選んでください。';
  }
  return null;
}
