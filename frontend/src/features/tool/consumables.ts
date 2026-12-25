import { say } from '../../shared/i18n/language';
import { slotName } from './placeNames';
import { needsPermission, offlineText } from '../../shared/utils/sendBlocked';
import type { DeviceInside } from './devices';
import { byIdNumber, matchesQuery, sortById } from '../../shared/utils/listing';
import type { Permissions } from '../auth/permissions';
import type { Condition } from './station';

/** 消耗品の所在。 */
export type ConsumableLocation =
  | { readonly kind: 'station'; readonly station: string }
  | { readonly kind: 'slot'; readonly device: string; readonly stocker: number; readonly slot: number }
  /** プレートに載って、装置のプレートの置き場所にある。 */
  | { readonly kind: 'plate'; readonly device: string; readonly place: number }
  | { readonly kind: 'processing'; readonly device: string }
  | { readonly kind: 'handover'; readonly device: string }
  /** AGV の中。積んでいる AGV がわからなければ null。 */
  | { readonly kind: 'agv'; readonly agv: string | null }
  | { readonly kind: 'unknown' };

/** 1個の消耗品の記録。 */
export interface ConsumableRecord {
  readonly id: string;
  readonly variety: string | null;
  readonly processKind: string | null;
  readonly condition: Condition | null;
  readonly location: ConsumableLocation;
  readonly needsCheck: boolean;
  /** 届ける・回収するの予約。transport は入っている搬送の番号（わからなければ null）、assigned は、その搬送に AGV を割り当て済みか。 */
  readonly reservation: { readonly transport: number | null; readonly assigned: boolean; readonly purpose: string } | null;
  readonly nomination: { readonly device: string; readonly assigned: boolean } | null;
  readonly shipping: boolean;
}

/** 登録・直すときの下書き。location は所在のキー（locationKey）、未選択は ''。 */
export interface RecordDraft {
  readonly id: string;
  readonly variety: string;
  readonly condition: Condition | null;
  readonly location: string;
}

export function locationLabel(location: ConsumableLocation): string {
  switch (location.kind) {
    case 'station':
      return location.station;
    case 'slot':
      return say({ ja: `${location.device} の${slotName(location.stocker, location.slot)}`, en: `${location.device} ${slotName(location.stocker, location.slot)}` });
    case 'plate':
      return say({ ja: `${location.device} の置き場所${location.place}`, en: `${location.device} place ${location.place}` });
    case 'processing':
      return say({ ja: `${location.device} の加工部`, en: `${location.device} processing section` });
    case 'handover':
      return say({ ja: `${location.device} の受け渡し部`, en: `${location.device} transfer section` });
    case 'agv':
      return location.agv === null ? say({ ja: 'AGV の中', en: 'On an AGV' }) : say({ ja: `${location.agv} の中`, en: `On ${location.agv}` });
    case 'unknown':
      return say({ ja: '所在不明', en: 'Unknown' });
  }
}

/** 所在を、選ぶ欄の値にするキー。同じ所在なら同じキーになる。 */
export function locationKey(location: ConsumableLocation): string {
  return JSON.stringify(location);
}

/** ID で探す：一部でも合うものを、ID の順に並べる。何も入れていなければ、何も出さない。 */
export function findConsumables(records: readonly ConsumableRecord[], query: string): ConsumableRecord[] {
  if (query.trim() === '') {
    return [];
  }
  return records.filter((r) => matchesQuery(r.id, query.trim())).sort((a, b) => byIdNumber(a.id, b.id));
}

/** 記録を直す・消すのを押せない理由（押せるなら null）。 */
export function editBlockedReason(record: ConsumableRecord, permissions: Permissions, action: 'stockUpdate' | 'stockDelete' = 'stockUpdate'): string | null {
  if (!permissions.has(action)) {
    return action === 'stockUpdate' ? needsPermission(say({ ja: '記録を直す', en: 'Correcting records' })) : needsPermission(say({ ja: '記録を消す', en: 'Deleting records' }));
  }
  switch (record.location.kind) {
    case 'agv':
      return say({ ja: 'AGV に積んでいる消耗品は、直したり消したりできません。', en: 'Consumables on an AGV cannot be corrected or deleted.' });
    case 'processing':
      return say({ ja: '加工部にある消耗品は、直したり消したりできません。', en: 'Consumables in a processing section cannot be corrected or deleted.' });
    case 'handover':
      return say({ ja: '受け渡し部にある消耗品は、直したり消したりできません。', en: 'Consumables in a transfer section cannot be corrected or deleted.' });
    default:
      break;
  }
  if (record.reservation?.assigned) {
    return say({ ja: `${record.reservation.transport === null ? say({ ja: '届ける・回収する搬送', en: 'deliver or collect it' }) : say({ ja: `搬送 #${record.reservation.transport}`, en: `transport #${record.reservation.transport}` })} に AGV を割り当て済みなので、直したり消したりできません。`, en: `An AGV is already assigned to ${record.reservation.transport === null ? say({ ja: '届ける・回収する搬送', en: 'deliver or collect it' }) : say({ ja: `搬送 #${record.reservation.transport}`, en: `transport #${record.reservation.transport}` })}, so it cannot be corrected or deleted.` });
  }
  if (record.shipping) {
    return say({ ja: '出庫を頼んでいる消耗品は、直したり消したりできません。', en: 'Consumables requested for shipment cannot be corrected or deleted.' });
  }
  return null;
}

/** 指名を押せない理由（押せるなら null）。ステーションにある、要確認でない新品で、予約も出庫の頼みもないものだけ。 */
export function nominateBlockedReason(record: ConsumableRecord, permissions: Permissions): string | null {
  if (!permissions.has('designate')) {
    return needsPermission(say({ ja: '指名と AGV での交換', en: 'Designating and swapping on an AGV' }));
  }
  const can = record.location.kind === 'station' && !record.needsCheck && record.condition === 'new' && record.reservation === null && !record.shipping;
  return can ? null : say({ ja: '指名できるのは、ステーションにある、要確認でない新品で、届ける予約も出庫の頼みもないものです。', en: 'Only new items at a station that do not need checking and have no delivery reservation or shipment request can be designated.' });
}

/** 指名の取り消しを押せない理由（押せるなら null）。割り当て前なら取り消せる。 */
export function cancelNominationBlockedReason(record: ConsumableRecord, permissions: Permissions): string | null {
  if (!permissions.has('cancelDesignation')) {
    return needsPermission(say({ ja: '指名の取り消し', en: 'Canceling designations' }));
  }
  return record.nomination?.assigned ? say({ ja: '届ける搬送に AGV を割り当て済みなので、指名を取り消せません。', en: 'An AGV is already assigned to deliver it, so the designation cannot be canceled.' }) : null;
}

/**
 * 登録・直すときに選べる所在：ステーションと、装置のストッカーの空きスロットと、プレートがある置き場所（「確かめてください」のところは除く。docs/domain/consumables.md「消耗品の在庫管理」）。
 * 直すときは、いまの所在も。品種が合うか、載る個数を超えないかは、サーバーが確かめる。
 */
export function locationOptions(stations: readonly string[], devices: readonly DeviceInside[], current: ConsumableLocation | null): ConsumableLocation[] {
  const options: ConsumableLocation[] = [...stations].sort(byIdNumber).map((station) => ({ kind: 'station', station }));
  for (const d of sortById(devices)) {
    d.stockers.forEach((s, i) => {
      if (s.layout === 'plate') {
        options.push(...s.places.filter((p) => p.plateType !== null && p.needsCheck !== true).map((p) => ({ kind: 'plate' as const, device: d.id, place: p.number })));
        return;
      }
      for (const slot of s.slots) {
        if (slot.content.kind === 'empty') {
          options.push({ kind: 'slot', device: d.id, stocker: i + 1, slot: slot.number });
        }
      }
    });
  }
  if (current !== null && current.kind !== 'unknown' && !options.some((o) => locationKey(o) === locationKey(current))) {
    options.push(current);
  }
  return options;
}

/** 直すときの下書き：いまの記録を入れ、記録にない項目（品種が不明、所在不明など）は未選択。 */
export function draftOfRecord(record: ConsumableRecord): RecordDraft {
  return {
    id: record.id,
    variety: record.variety ?? '',
    condition: record.condition,
    location: record.location.kind === 'unknown' ? '' : locationKey(record.location),
  };
}

export type RecordMode = { readonly mode: 'register'; readonly existingIds: readonly string[] } | { readonly mode: 'edit'; readonly original: RecordDraft };

/** 保存できない理由（保存できるなら null）。すべて入れるまで保存できない。直すときは、何か変えるまで保存できない。 */
export function recordProblem(draft: RecordDraft, mode: RecordMode): string | null {
  if (draft.id.trim() === '') {
    return say({ ja: 'ID を入れてください。', en: 'Enter an ID.' });
  }
  if (draft.variety === '') {
    return say({ ja: '品種を選んでください。', en: 'Choose a variety.' });
  }
  if (draft.condition === null) {
    return say({ ja: '新品か中古品かを選んでください。', en: 'Choose new or used.' });
  }
  if (draft.location === '') {
    return say({ ja: '所在を選んでください。', en: 'Choose a location.' });
  }
  if (mode.mode === 'register' && mode.existingIds.includes(draft.id.trim())) {
    return say({ ja: `${draft.id.trim()} は、もう登録してあります。`, en: `${draft.id.trim()} is already registered.` });
  }
  if (mode.mode === 'edit' && draft.variety === mode.original.variety && draft.condition === mode.original.condition && draft.location === mode.original.location) {
    return say({ ja: '変えたところがありません。', en: 'Nothing has changed.' });
  }
  return null;
}

/** 在庫の手入力（登録する、直す、消す）を、つながっていなくて送れないわけ。 */
export const manualOffline = () => offlineText(say({ ja: '在庫の手入力はできません', en: 'stock cannot be entered manually' }));
