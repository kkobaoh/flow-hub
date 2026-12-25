import { conditionLabel } from '../station';
import { say, noted } from '../../../shared/i18n/language';
import { CHECK_REASONS, type CheckReason } from '../checkReasons';
import { agvId } from '../../fleet/agv';
import type { ConsumableHit } from '../../routing/ListPanel';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import { locationLabel, type ConsumableLocation, type ConsumableRecord } from '../consumables';
import { equipmentId } from '../equipment';
import type { ServerCondition } from './equipmentStatus';
import { assertRecord, flag, isRecord, oneOf, optionalText, positive, text } from '../../../shared/api/wire';

/** 届ける・回収するの予約（サーバーの ReservationView）。 */
export interface ReservationData {
  readonly kind: 'delivery' | 'recovery';
  /** 届け先の装置（届けるときだけ）。 */
  readonly device: string | null;
  /** 入っている搬送の番号（わからなければ null）。 */
  readonly transport: number | null;
  /** その搬送に AGV を割り当て済みか。 */
  readonly assigned: boolean;
}

/** サーバーから届く、1個の消耗品の記録。 */
export interface ConsumableData {
  readonly id: string;
  readonly variety: string | null;
  readonly processType: string | null;
  readonly condition: ServerCondition;
  readonly location: ConsumableLocation;
  /** 要確認のわけ。要確認でなければ null。 */
  readonly checkReason: CheckReason | null;
  readonly reservation: ReservationData | null;
  readonly designation: { readonly device: string; readonly assigned: boolean } | null;
  readonly shipping: boolean;
}

/** サーバーから届く、すべての消耗品の記録。変わるたびに番号が進む。 */
export interface ConsumablesSnapshot extends Versioned {
  readonly consumables: readonly ConsumableData[];
}

function location(value: unknown, what: string): ConsumableLocation {
  assertRecord(value, what);
  const kind = oneOf(value.kind, ['station', 'slot', 'plate', 'processing', 'handover', 'agv', 'unknown'] as const, what);
  switch (kind) {
    case 'station':
      return { kind, station: text(value.stationSerialNumber, `${what}のステーション`) };
    case 'slot':
      return { kind, device: text(value.deviceSerialNumber, `${what}の装置`), stocker: positive(value.stocker, `${what}のストッカー`), slot: positive(value.slot, `${what}のスロット`) };
    case 'plate':
      return { kind, device: text(value.deviceSerialNumber, `${what}の装置`), place: positive(value.place, `${what}の置き場所`) };
    case 'processing':
    case 'handover':
      return { kind, device: text(value.deviceSerialNumber, `${what}の装置`) };
    case 'agv':
      return { kind, agv: optionalText(value.agvSerialNumber, `${what}の AGV`) };
    case 'unknown':
      return { kind };
    default:
      throw new Error(`知らない所在です: ${JSON.stringify(kind satisfies never)}`);
  }
}

function parseConsumable(value: unknown): ConsumableData {
  assertRecord(value, '消耗品');
  const id = text(value.id, '消耗品の ID');
  const r = value.reservation;
  const d = value.designation;
  if ((r !== null && !isRecord(r)) || (d !== null && !isRecord(d))) {
    throw new TypeError(`${id} の予約か指名の形が正しくありません。`);
  }
  return {
    id,
    variety: optionalText(value.variety, `${id} の品種`),
    processType: optionalText(value.processType, `${id} の加工の種類`),
    condition: value.condition === null ? null : oneOf(value.condition, ['new', 'used'] as const, `${id} の新品・中古品`),
    location: location(value.location, `${id} の所在`),
    checkReason: value.checkReason === null ? null : oneOf(value.checkReason, CHECK_REASONS, `${id} の要確認のわけ`),
    reservation:
      r === null
        ? null
        : {
            kind: oneOf(r.kind, ['delivery', 'recovery'] as const, `${id} の予約`),
            device: optionalText(r.deviceSerialNumber, `${id} の予約の装置`),
            transport: r.transport === null ? null : positive(r.transport, `${id} の予約の搬送の番号`),
            assigned: flag(r.assigned, `${id} の予約の割り当て`),
          },
    designation: d === null ? null : { device: text(d.deviceSerialNumber, `${id} の指名の装置`), assigned: flag(d.assigned, `${id} の指名の割り当て`) },
    shipping: flag(value.shipping, `${id} の出庫の頼み`),
  };
}

/** サーバーから届いた値を検証して、すべての消耗品の記録にする。形が正しくなければ例外にする。 */
export function parseConsumables(value: unknown): ConsumablesSnapshot {
  if (!isRecord(value) || !Array.isArray(value.consumables)) {
    throw new TypeError('消耗品の記録の形が正しくありません。');
  }
  return { version: parseVersion(value.version, '消耗品の記録'), consumables: value.consumables.map(parseConsumable) };
}

/** 予約の目的の文（届ける先か、回収すること）。 */
const purposeOf = (r: ReservationData): string => (r.kind === 'delivery' ? say({ ja: `${r.device ?? say({ ja: '装置', en: 'the device' })} へ届ける`, en: `Deliver to ${r.device ?? say({ ja: '装置', en: 'the device' })}` }) : say({ ja: '装置から回収する', en: 'Collect from the device' }));

/** サーバーから届いた記録を、消耗品の検索の画面に出す形にする。 */
export function toRecord(d: ConsumableData): ConsumableRecord {
  return {
    id: d.id,
    variety: d.variety,
    processKind: d.processType,
    condition: d.condition,
    location: d.location,
    needsCheck: d.checkReason !== null,
    reservation: d.reservation === null ? null : { transport: d.reservation.transport, assigned: d.reservation.assigned, purpose: purposeOf(d.reservation) },
    nomination: d.designation,
    shipping: d.shipping,
  };
}

/** マップの「消耗品を探す」に出す状態の文（要確認、出庫を頼んだ、予約、指名の順に1つ）。 */
function statusOf(d: ConsumableData): string {
  if (d.checkReason !== null) {
    return say({ ja: '要確認', en: 'Needs checking' });
  }
  if (d.shipping) {
    return say({ ja: '出庫を頼んだ', en: 'Shipment requested' });
  }
  if (d.reservation !== null) {
    const label = d.reservation.kind === 'delivery' ? say({ ja: '届ける予約あり', en: 'Reserved for delivery' }) : say({ ja: '回収の予約あり', en: 'Reserved for collection' });
    const number = d.reservation.transport === null ? '' : say({ ja: `搬送 #${d.reservation.transport}、`, en: `transport #${d.reservation.transport}, ` });
    return noted(label, `${number}${purposeOf(d.reservation)}`);
  }
  if (d.designation !== null) {
    return say({ ja: `指名あり（${d.designation.device}）`, en: `Designated (${d.designation.device})` });
  }
  return say({ ja: '予約なし', en: 'No reservation' });
}

/** マップで目立たせる場所（AGV か、装置かステーション）。所在不明や、積んでいる AGV がわからなければ null。 */
function placeOf(l: ConsumableLocation): ConsumableHit['at'] {
  switch (l.kind) {
    case 'station':
      return { kind: 'equipment', id: equipmentId(l.station) };
    case 'slot':
    case 'plate':
    case 'processing':
    case 'handover':
      return { kind: 'equipment', id: equipmentId(l.device) };
    case 'agv':
      return l.agv === null ? null : { kind: 'agv', id: agvId(l.agv) };
    case 'unknown':
      return null;
    default:
      throw new Error(`知らない所在です: ${JSON.stringify(l satisfies never)}`);
  }
}

/** サーバーから届いた記録を、マップの「消耗品を探す」に出す形にする。 */
export function toHit(d: ConsumableData): ConsumableHit {
  const record = toRecord(d);
  return {
    id: d.id,
    variety: d.variety ?? say({ ja: '不明', en: 'Unknown' }),
    condition: record.condition !== null ? conditionLabel[record.condition] : say({ ja: '不明', en: 'Unknown' }),
    where: locationLabel(d.location),
    status: statusOf(d),
    at: placeOf(d.location),
  };
}
