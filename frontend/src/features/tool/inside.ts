import { say, sayEach, together } from '../../shared/i18n/language';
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
  StationItemStatus,
  StationPlateRequest,
  StationStatus,
} from './api/equipmentStatus';
import type { DeviceInside, HeldConsumable, PlatePlaceBox, SettingRow, Slot, Stocker } from './devices';
import { equipmentId } from './equipment';
import { conditionLabel, type StationInventory, type StationItemState, type StationPlateRow } from './station';


const recoveryLabel: Record<RecoveryReason, string> = sayEach({
  mismatch: { ja: 'ID の食い違い', en: 'ID mismatch' },
  notInSetting: { ja: '設定にない', en: 'not in the settings' },
  surplus: { ja: '設定より多い', en: 'more than the setting' },
  discard: { ja: '廃棄', en: 'discard' },
});

/** 装置の中にある消耗品を、画面に出す形にする。where は、加工部や受け渡し部にあるときに添える言葉。 */
function heldOf(h: HeldStatus, where: string | null = null): HeldConsumable {
  const variety = h.variety ?? say({ ja: '不明な消耗品', en: 'Unknown consumable' });
  if (h.mismatched) {
    const recovery = h.recovery.state === 'requested' ? say({ ja: '回収を頼んだ', en: 'Collection requested' }) : say({ ja: '回収を待っている', en: 'Waiting for collection' });
    return { id: h.id, variety, note: say({ ja: `ID が食い違った。${recovery}`, en: `ID mismatch. ${recovery}` }), tone: 'blocked' };
  }
  const condition = h.condition !== null ? conditionLabel[h.condition] : say({ ja: '状態は不明', en: 'Condition unknown' });
  switch (h.recovery.state) {
    case 'none':
      return { id: h.id, variety, note: where === null ? condition : together(condition, where), tone: 'normal' };
    case 'needed':
      return { id: h.id, variety, note: say({ ja: `${condition}・回収する（${recoveryLabel[h.recovery.reason]}）`, en: `${condition}, to be collected (${recoveryLabel[h.recovery.reason]})` }), tone: 'collect' };
    case 'requested':
      return { id: h.id, variety, note: say({ ja: `${condition}・回収を頼んだ${h.discardRequested ? say({ ja: '（廃棄）', en: ' (discard)' }) : ''}`, en: `${condition}, collection requested${h.discardRequested ? say({ ja: '（廃棄）', en: ' (discard)' }) : ''}` }), tone: 'collect' };
    default:
      throw new Error(`知らない回収の様子です: ${JSON.stringify(h.recovery satisfies never)}`);
  }
}

/** プレートに載っている消耗品。廃棄リクエストを受けたものは、目立たせる。 */
function plateItemOf(h: HeldStatus): HeldConsumable {
  const item = heldOf(h);
  return h.discardRequested && h.recovery.state === 'none' && !h.mismatched ? { ...item, note: say({ ja: `${item.note}・廃棄`, en: `${item.note}, discard` }), tone: 'collect' } : item;
}

export const plateStageLabel: Record<PlateStage, string> = sayEach({
  requested: { ja: '応答を待っている', en: 'waiting for a response' },
  accepted: { ja: '作れると応答', en: 'the station can make it' },
  made: { ja: 'できた。届ける途中', en: 'ready, being delivered' },
});

/** 置いてあるプレートの様子の文。 */
function placedState(recovery: PlateRecovery): Pick<PlatePlaceBox, 'state' | 'tone'> {
  switch (recovery.state) {
    case 'none':
      return { state: say({ ja: 'プレートがある（まだ使う）', en: 'Has a plate (still in use)' }), tone: 'ok' };
    case 'decided': {
      const why = recovery.reason === 'allDiscarded' ? say({ ja: 'すべて廃棄。', en: 'All to be discarded. ' }) : say({ ja: '装置の指示で回収する。', en: 'To be collected on the device\'s request. ' });
      return { state: `${why}${recovery.waitingForProcessing ? say({ ja: '加工部のものが戻るのを待っている', en: 'Waiting for items in the processing section to return' }) : say({ ja: '回収を頼むのを待っている', en: 'Waiting to request collection' })}`, tone: 'attention' };
    }
    case 'requested': {
      const doing = recovery.reason === 'allDiscarded' ? say({ ja: 'すべて廃棄。回収する途中', en: 'All to be discarded. Being collected' }) : say({ ja: '装置の指示で回収する途中', en: 'Being collected on the device\'s request' });
      return { state: say({ ja: `${doing}（搬送 #${recovery.transport}）`, en: `${doing} (transport #${recovery.transport})` }), tone: 'attention' };
    }
    default:
      throw new Error(`知らない回収の様子です: ${JSON.stringify(recovery satisfies never)}`);
  }
}

/** 「確かめてください」の置き場所の様子の文。 */
const NEEDS_CHECK_STATE = { ja: '確かめてください（届けるプレートが所在不明になりました）', en: 'Check this place (the location of the plate to be delivered is unknown)' };

/** プレートの置き場所1つを、画面に出す形にする。「確かめてください」なら、プレートの様子より先に知らせる。 */
function placeBoxOf(p: PlatePlaceStatus): PlatePlaceBox {
  const box = plateBoxOf(p);
  return p.needsCheck ? { ...box, state: say(NEEDS_CHECK_STATE), tone: 'attention', needsCheck: true } : box;
}

function plateBoxOf(p: PlatePlaceStatus): PlatePlaceBox {
  switch (p.plate.kind) {
    case 'none':
      return { number: p.place, plateType: null, items: [], state: say({ ja: '空き', en: 'Free' }), tone: 'quiet' };
    case 'requested':
      return { number: p.place, plateType: null, items: [], state: say({ ja: `ステーション ${p.plate.station} に頼んでいる（${plateStageLabel[p.plate.stage]}）`, en: `Requested from station ${p.plate.station} (${plateStageLabel[p.plate.stage]})` }), tone: 'quiet' };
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
  return { name: say({ ja: `ストッカー（プレートの置き場所 ${places.length}枚）`, en: `Stocker (plate places: ${places.length})` }), layout: 'plate', places: places.map(placeBoxOf) };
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
    .map(([number, slots]) => ({ name: say({ ja: `ストッカー${number}`, en: `Stocker ${number}` }), layout: 'slots', slots: slots.sort((a, b) => a.number - b.number) }));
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
    processing: s.processing.map((h) => heldOf(h, say({ ja: '加工部に取り込み中', en: 'In the processing section' }))),
    stockers: stockersOf(s),
    handover: s.handover.map((h) => heldOf(h, say({ ja: '受け渡し部にある', en: 'In the transfer section' }))),
    setting: s.stocker.map((l) => ({ variety: l.variety, target: l.target, have: l.have, priority: l.priority, status: settingStatus(l.target, l.have) })),
    places: s.platePlaces.map((p) => {
      const { state, tone, needsCheck } = placeBoxOf(p);
      return { number: p.place, counts: p.counts, priority: p.priority, state, tone, ...(needsCheck ? { needsCheck } : {}) };
    }),
  };
}

const checkReasonText: Record<CheckReason, string> = sayEach({
  unregisteredId: { ja: '登録されていない ID として入ってきました。', en: 'It arrived with an unregistered ID. ' },
  foundAfterLost: { ja: '所在不明だったものが、ステーションで見つかりました。', en: 'Its location was unknown and it was found at a station. ' },
  idMismatch: { ja: '装置で ID が食い違ったので、回収しました。', en: 'Its ID did not match at the device, so it was collected. ' },
  unhandledKind: { ja: 'このステーションが扱えない種類の消耗品が入りました。', en: 'A consumable type this station does not handle was put in. ' },
  returnedAfterDiscard: { ja: '廃棄したはずの ID が、また入ってきました。', en: 'An ID that had been discarded arrived again. ' },
});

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
    items: s.items.map((i) => ({ id: i.id, variety: i.variety, condition: i.condition, receivedAt: i.arrivedAt, state: itemStateOf(i.state) })),
    emptyPlates: s.emptyPlates,
    plateRequests: s.plateRequests.map(plateRowOf),
  };
}

/** ステーションに頼んでいるプレートを、画面に出す形にする。応答がないものは、段階より先に知らせる。 */
function plateRowOf(r: StationPlateRequest): StationPlateRow {
  const base = { request: r.request, requestedAt: r.requestedAt, to: say({ ja: `${r.device} の置き場所${r.place}`, en: `${r.device} place ${r.place}` }), contents: r.contents.map((c) => say({ ja: `${c.variety} ${c.count}個`, en: `${c.variety} x${c.count}` })).join(listSeparator()) };
  if (r.unanswered) {
    return { ...base, state: say({ ja: '応答がない', en: 'No response' }), tone: 'attention', note: say({ ja: '頼んでから決まった時間たっても、応答もできた知らせもありません。ステーションを確かめてください。', en: 'The set time has passed since the request, with no response and no report that it is ready. Check the station.' }) };
  }
  return { ...base, state: plateStageLabel[r.stage], tone: r.stage === 'requested' ? 'quiet' : 'ok', note: null };
}
