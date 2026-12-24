import { equipmentId, type EquipmentOnMap } from '../../tool/equipment';
import { heading, panelId, type Connection, type MapLayout, type Panel, PANEL_TYPES } from '../model';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';
import { assertRecord, flag, int, list, oneOf, text } from '../../../shared/api/wire';

/** サーバーから届くマップの様子（公開中の版と、その上に描く装置とステーション）。版が変わるか、装置とステーションが変わるたびに番号が進む。 */
export interface MapSnapshot extends Versioned {
  /** 公開中のマップの版の番号。まだ公開していなければ 0（パネルは空）。 */
  readonly mapVersion: number;
  readonly layout: MapLayout;
  /** マップに描く装置とステーション（気をつけることは、まだサーバーから届かないので空）。 */
  readonly equipment: readonly EquipmentOnMap[];
}

function parsePanel(value: unknown): Panel {
  assertRecord(value, 'パネル');
  const id = text(value.id, 'パネルの ID');
  const panel: Panel = {
    id: panelId(id),
    type: oneOf(value.type, PANEL_TYPES, `パネル ${id} の種類`),
    hasChargingPin: flag(value.hasChargingPin, `パネル ${id} の充電ピンの有無`),
    column: int(value.column, `パネル ${id} の列`),
    row: int(value.row, `パネル ${id} の行`),
    crossOffsetMm: { x: int(value.crossOffsetEastMm, `パネル ${id} の十字のずれ`), y: int(value.crossOffsetSouthMm, `パネル ${id} の十字のずれ`) },
  };
  return value.carrierLoweringHeading === null || value.carrierLoweringHeading === undefined
    ? panel
    : { ...panel, carrierLoweringHeading: heading(int(value.carrierLoweringHeading, `パネル ${id} の下ろす角度`)) };
}

function parseConnection(value: unknown): Connection {
  assertRecord(value, 'つながり');
  return {
    from: panelId(text(value.from, 'つながりの端')),
    to: panelId(text(value.to, 'つながりの端')),
    distanceMm: int(value.distanceMm, 'つながりの距離'),
    heading: heading(int(value.heading, 'つながりの向き')),
    oneWay: flag(value.oneWay, 'つながりが一方通行か'),
  };
}

function parseEquipment(value: unknown): EquipmentOnMap {
  assertRecord(value, '装置かステーション');
  assertRecord(value.outline, '装置かステーションの外形');
  const kind = oneOf(value.kind, ['device', 'station'] as const, '装置かステーションか');
  const id = text(value.serialNumber, '装置かステーションのシリアルナンバー');
  const width = int(value.outline.widthMm, `${id} の外形の幅`);
  const height = int(value.outline.heightMm, `${id} の外形の奥行き`);
  if (width < 1 || height < 1) {
    throw new TypeError(`${id} の外形の幅と奥行きは 1 以上にしてください。`);
  }
  return {
    id: equipmentId(id),
    kind,
    panel: panelId(text(value.panel, `${id} の受け渡しパネル`)),
    outlineMm: { x: int(value.outline.xMm, `${id} の外形の位置`), y: int(value.outline.yMm, `${id} の外形の位置`), width, height },
    attentions: [],
  };
}

/** サーバーから届いた値を検証して、マップの様子にする。形が正しくなければ例外にする。 */
export function parseMap(value: unknown): MapSnapshot {
  assertRecord(value, 'マップの様子');
  const mapVersion = int(value.mapVersion, 'マップの版の番号');
  const panelSizeMm = int(value.panelSizeMm, 'パネルの一辺の長さ');
  const panels = list(value.panels, 'パネル').map(parsePanel);
  if (panels.length > 0 && panelSizeMm < 1) {
    throw new TypeError('パネルの一辺の長さは 1 以上にしてください。');
  }
  return {
    version: parseVersion(value.version, 'マップの様子'),
    mapVersion,
    layout: { panelSizeMm, panels, connections: list(value.connections, 'つながり').map(parseConnection) },
    equipment: list(value.equipment, '装置とステーション').map(parseEquipment),
  };
}
