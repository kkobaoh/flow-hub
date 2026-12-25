import { listSeparator } from '../../shared/i18n/language';
import type { CheckReason } from './checkReasons';
import { panelId } from '../routing/model';
import type {
  DeviceStatus,
  HeldStatus,
  PlatePlaceStatus,
  PlateRecovery,
  PlateStage,
  RecoveryReason,
  ServerCondition,
  StationItemStatus,
  StationPlateRequest,
  StationStatus,
} from './api/equipmentStatus';
import type { DeviceInside, HeldConsumable, PlatePlaceBox, SettingRow, Slot, Stocker } from './devices';
import { equipmentId } from './equipment';
import type { Condition, StationInventory, StationItemState, StationPlateRow } from './station';

const conditionLabel = (condition: ServerCondition): Condition | null => (condition === 'new' ? '新品' : condition === 'used' ? '中古品' : null);

const recoveryLabel: Record<RecoveryReason, string> = {
  mismatch: 'ID の食い違い',
  notInSetting: '設定にない',
  surplus: '設定より多い',
  discard: '廃棄',
};

/** 装置の中にある消耗品を、画面に出す形にする。where は、加工部や受け渡し部にあるときに添える言葉。 */
function heldOf(h: HeldStatus, where: string | null = null): HeldConsumable {
  const variety = h.variety ?? '不明な消耗品';
  if (h.mismatched) {
    const recovery = h.recovery.state === 'requested' ? '回収を頼んだ' : '回収を待っている';
    return { id: h.id, variety, note: `ID が食い違った。${recovery}`, tone: 'blocked' };
  }
  const condition = conditionLabel(h.condition) ?? '状態は不明';
  switch (h.recovery.state) {
    case 'none':
      return { id: h.id, variety, note: where === null ? condition : `${condition}・${where}`, tone: 'normal' };
    case 'needed':
      return { id: h.id, variety, note: `${condition}・回収する（${recoveryLabel[h.recovery.reason]}）`, tone: 'collect' };
    case 'requested':
      return { id: h.id, variety, note: `${condition}・回収を頼んだ${h.discardRequested ? '（廃棄）' : ''}`, tone: 'collect' };
    default:
      throw new Error(`知らない回収の様子です: ${JSON.stringify(h.recovery satisfies never)}`);
  }
}

/** プレートに載っている消耗品。廃棄リクエストを受けたものは、目立たせる。 */
function plateItemOf(h: HeldStatus): HeldConsumable {
  const item = heldOf(h);
  return h.discardRequested && h.recovery.state === 'none' && !h.mismatched ? { ...item, note: `${item.note}・廃棄`, tone: 'collect' } : item;
}

export const plateStageLabel: Record<PlateStage, string> = {
  requested: '応答を待っている',
  accepted: '作れると応答',
  made: 'できた。届ける途中',
};

/** 置いてあるプレートの様子の文。 */
function placedState(recovery: PlateRecovery): Pick<PlatePlaceBox, 'state' | 'tone'> {
  switch (recovery.state) {
    case 'none':
      return { state: 'プレートがある（まだ使う）', tone: 'ok' };
    case 'decided': {
      const why = recovery.reason === 'allDiscarded' ? 'すべて廃棄。' : '装置の指示で回収する。';
      return { state: `${why}${recovery.waitingForProcessing ? '加工部のものが戻るのを待っている' : '回収を頼むのを待っている'}`, tone: 'attention' };
    }
    case 'requested': {
      const doing = recovery.reason === 'allDiscarded' ? 'すべて廃棄。回収する途中' : '装置の指示で回収する途中';
      return { state: `${doing}（搬送 #${recovery.transport}）`, tone: 'attention' };
    }
    default:
      throw new Error(`知らない回収の様子です: ${JSON.stringify(recovery satisfies never)}`);
  }
}

/** 「確かめてください」の置き場所の様子の文。 */
const NEEDS_CHECK_STATE = '確かめてください（届けるプレートが所在不明になりました）';

/** プレートの置き場所1つを、画面に出す形にする。「確かめてください」なら、プレートの様子より先に知らせる。 */
function placeBoxOf(p: PlatePlaceStatus): PlatePlaceBox {
  const box = plateBoxOf(p);
  return p.needsCheck ? { ...box, state: NEEDS_CHECK_STATE, tone: 'attention', needsCheck: true } : box;
}

function plateBoxOf(p: PlatePlaceStatus): PlatePlaceBox {
  switch (p.plate.kind) {
    case 'none':
      return { number: p.place, plateType: null, items: [], state: '空き', tone: 'quiet' };
    case 'requested':
      return { number: p.place, plateType: null, items: [], state: `ステーション ${p.plate.station} に頼んでいる（${plateStageLabel[p.plate.stage]}）`, tone: 'quiet' };
    case 'placed':
      return { number: p.place, plateType: p.plate.plateType, items: p.plate.consumables.map(plateItemOf), ...placedState(p.plate.recovery) };
    default:
      throw new Error(`知らない置き場所のプレートです: ${JSON.stringify(p.plate satisfies never)}`);
  }
}

/** スロットをストッカーの番号ごとにまとめ、プレートの置き場所があれば、そのあとに置き場所のストッカーを足す。 */
function stockersOf(s: DeviceStatus): Stocker[] {
  return [...slotStockersOf(s), ...(s.platePlaces.length === 0 ? [] : [plateStockerOf(s.platePlaces)])];
}

function plateStockerOf(places: readonly PlatePlaceStatus[]): Stocker {
  return { name: `ストッカー（プレートの置き場所 ${places.length}枚）`, layout: 'plate', places: places.map(placeBoxOf) };
}

/** スロットを、ストッカーの番号ごとにまとめる。 */
function slotStockersOf(s: DeviceStatus): Stocker[] {
  const byStocker = new Map<number, Slot[]>();
  for (const slot of s.stockerSlots) {
    const slots = byStocker.get(slot.stocker) ?? [];
    slots.push({ number: slot.slot, content: slot.consumable === null ? { kind: 'empty' } : { kind: 'held', consumable: heldOf(slot.consumable) } });
    byStocker.set(slot.stocker, slots);
  }
  return [...byStocker.entries()]
    .sort(([a], [b]) => a - b)
    .map(([number, slots]) => ({ name: `ストッカー${number}`, layout: 'slots', slots: slots.sort((a, b) => a.number - b.number) }));
}

/** 品種ごとの状態：設定にない（設定の個数が 0）、足りない、設定より多い、足りている。 */
function settingStatus(target: number, have: number): SettingRow['status'] {
  if (target === 0) {
    return 'notInSetting';
  }
  return have < target ? 'short' : have > target ? 'excess' : 'enough';
}

/** サーバーから届いた装置の様子を、装置とストッカーの画面に出す形にする。 */
export function deviceInsideOf(s: DeviceStatus): DeviceInside {
  return {
    id: equipmentId(s.id),
    panel: panelId(s.panel),
    processing: s.processing.map((h) => heldOf(h, '加工部に取り込み中')),
    stockers: stockersOf(s),
    handover: s.handover.map((h) => heldOf(h, '受け渡し部にある')),
    setting: s.stocker.map((l) => ({ variety: l.variety, target: l.target, have: l.have, priority: l.priority, status: settingStatus(l.target, l.have) })),
    places: s.platePlaces.map((p) => {
      const { state, tone, needsCheck } = placeBoxOf(p);
      return { number: p.place, counts: p.counts, priority: p.priority, state, tone, ...(needsCheck ? { needsCheck } : {}) };
    }),
  };
}

const checkReasonText: Record<CheckReason, string> = {
  unregisteredId: '登録されていない ID として入ってきました。',
  foundAfterLost: '所在不明だったものが、ステーションで見つかりました。',
  idMismatch: '装置で ID が食い違ったので、回収しました。',
  unhandledKind: 'このステーションが扱えない種類の消耗品が入りました。',
  returnedAfterDiscard: '廃棄したはずの ID が、また入ってきました。',
};

function itemStateOf(state: StationItemStatus): StationItemState {
  switch (state.kind) {
    case 'deliverable':
      return { kind: 'available' };
    case 'reserved':
      return { kind: 'reserved', device: state.device };
    case 'designated':
      return { kind: 'nominated', device: state.device };
    case 'needsCheck':
      return { kind: 'needsCheck', reason: checkReasonText[state.reason], ...(state.shipmentRequested && { shipmentRequested: true }) };
    case 'shipping':
      return { kind: 'shipping' };
    case 'notDeliverable':
      return { kind: 'notDeliverable' };
    default:
      throw new Error(`知らない状態です: ${JSON.stringify(state satisfies never)}`);
  }
}

/** サーバーから届いたステーションの様子を、ステーションの在庫の画面に出す形にする。 */
export function stationInventoryOf(s: StationStatus): StationInventory {
  return {
    id: equipmentId(s.id),
    panel: panelId(s.panel),
    summary: s.stock.map((l) => ({ variety: l.variety, available: l.available, reserved: l.reserved, replenishWaiting: l.replenishWaiting })),
    items: s.items.map((i) => ({ id: i.id, variety: i.variety, condition: conditionLabel(i.condition), receivedAt: i.arrivedAt, state: itemStateOf(i.state) })),
    emptyPlates: s.emptyPlates,
    plateRequests: s.plateRequests.map(plateRowOf),
  };
}

/** ステーションに頼んでいるプレートを、画面に出す形にする。応答がないものは、段階より先に知らせる。 */
function plateRowOf(r: StationPlateRequest): StationPlateRow {
  const base = { request: r.request, requestedAt: r.requestedAt, to: `${r.device} の置き場所${r.place}`, contents: r.contents.map((c) => `${c.variety} ${c.count}個`).join(listSeparator()) };
  if (r.unanswered) {
    return { ...base, state: '応答がない', tone: 'attention', note: '頼んでから決まった時間たっても、応答もできた知らせもありません。ステーションを確かめてください。' };
  }
  return { ...base, state: plateStageLabel[r.stage], tone: r.stage === 'requested' ? 'quiet' : 'ok', note: null };
}
