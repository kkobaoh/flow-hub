import { say } from '../../shared/i18n/language';
import { listSeparator } from '../../shared/i18n/language';
import { slotName } from './placeNames';
import type { DeviceStatus, EquipmentStatusSnapshot, StationStatus } from './api/equipmentStatus';
import type { Attention, AttentionKind, EquipmentOnMap } from './equipment';
import type { EquipmentDetail } from './EquipmentCard';
import { conditionTag, deviceConditions, EMPTY_WORK_WATCH, type WorkWatch } from '../work/api/workWatch';

type Details = Partial<Record<AttentionKind, string>>;

/** 数が 1 以上のものだけを、気をつけることにする。 */
function attentionsOf(counts: readonly (readonly [AttentionKind, number])[]): Attention[] {
  return counts.filter(([, n]) => n > 0).map(([kind, count]) => ({ kind, count }));
}

function deviceDetails(s: DeviceStatus): Details {
  const details: Details = {};
  if (s.shortage > 0) {
    details.shortage = say({ ja: `届ける途中のものを引いて、まだ ${s.shortage}個足りません。`, en: `Still ${s.shortage} short, not counting those being delivered.` });
  }
  if (s.collectWaiting > 0) {
    details.collectWaiting = say({ ja: `${s.collectWaiting}個の回収を待っています。`, en: `${s.collectWaiting} waiting for collection.` });
  }
  if (s.mismatchedSlots.length > 0) {
    const slots = s.mismatchedSlots.map((p) => slotName(p.stocker, p.slot)).join(listSeparator());
    details.idMismatch = say({ ja: `${slots} の ID が記録と合いませんでした。AGV で回収して、ステーションで現物を確かめます。`, en: `The IDs at ${slots} did not match the records. They will be collected by an AGV and checked at a station.` });
  }
  if (s.setupErrors.length > 0) {
    details.setupError = say({ ja: `${s.setupErrors.join(listSeparator())} がストッカーの設定にありません。設定を変えるか、装置の段取りを確かめてください。`, en: `${s.setupErrors.join(listSeparator())}: not in the stocker settings. Change the settings or check the device setup.` });
  }
  return details;
}

function stationDetails(s: StationStatus): Details {
  const details: Details = {};
  if (s.needsCheck > 0) {
    details.needsCheck = say({ ja: `要確認の消耗品が ${s.needsCheck}個あります。現物を確かめて直してください。`, en: `${s.needsCheck} consumables need checking. Check the actual items and correct the records.` });
  }
  if (s.replenishWaiting > 0) {
    details.replenishWaiting = say({ ja: `補充を頼んで、まだ ${s.replenishWaiting}個入っていません。`, en: `Replenishment requested; ${s.replenishWaiting} have not arrived yet.` });
  }
  return details;
}

/**
 * マップに描き、カードに出す装置とステーション。位置と外形はマップの様子から、気をつけることと中身（ストッカー、在庫）は装置とステーションの様子から取る。
 * 様子がまだ届いていないものは、中身を空にする。
 * ワークのコネクテッドの見える化（watch）に様子のある装置には、装置の様子と先回りの AGV、マップに出す札を付ける（なければ、何も足さない）。
 */
export function equipmentDetails(onMap: readonly EquipmentOnMap[], statuses: EquipmentStatusSnapshot | null, watch: WorkWatch = EMPTY_WORK_WATCH): EquipmentDetail[] {
  return onMap.map((e): EquipmentDetail => {
    const detail = consumableDetail(e, statuses);
    const watched = detail.kind === 'device' ? watch.devices.find((d) => d.serialNumber === e.id) : undefined;
    return detail.kind === 'device' && watched
      ? {
          ...detail,
          work: { device: watched, preposition: watch.prepositions.find((p) => p.deviceSerialNumber === watched.serialNumber) ?? null },
          conditionTags: deviceConditions(watched).map(conditionTag),
        }
      : detail;
  });
}

/** 消耗品のぶん（気をつけること、ストッカー、在庫）。 */
function consumableDetail(e: EquipmentOnMap, statuses: EquipmentStatusSnapshot | null): EquipmentDetail {
  const base = { id: e.id, panel: e.panel, outlineMm: e.outlineMm };
  if (e.kind === 'station') {
    const s = statuses?.stations.find((x) => x.id === e.id);
    return s
      ? {
          ...base,
          kind: 'station',
          attentions: attentionsOf([
            ['needsCheck', s.needsCheck],
            ['replenishWaiting', s.replenishWaiting],
          ]),
          details: stationDetails(s),
          stock: s.stock,
        }
      : { ...base, kind: 'station', attentions: [], details: {}, stock: [] };
  }
  const s = statuses?.devices.find((x) => x.id === e.id);
  return s
    ? {
        ...base,
        kind: 'device',
        attentions: attentionsOf([
          ['shortage', s.shortage],
          ['collectWaiting', s.collectWaiting],
          ['idMismatch', s.mismatchedSlots.length],
          ['setupError', s.setupErrors.length],
        ]),
        details: deviceDetails(s),
        stocker: s.stocker,
        slots: s.slots,
      }
    : { ...base, kind: 'device', attentions: [], details: {}, stocker: [], slots: { total: 0, free: 0, delivering: 0 } };
}
