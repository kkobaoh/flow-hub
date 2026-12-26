import type { LocalizedText } from '../../shared/i18n/language';
import { parseAgvs, type AgvsSnapshot } from '../../features/fleet/api/agvSnapshots';
import { parseMap, type MapSnapshot } from '../../features/routing/api/mapSnapshot';
import { parseEquipmentStatus, type EquipmentStatusSnapshot } from '../../features/tool/api/equipmentStatus';
import { parseTransports, type TransportsSnapshot } from '../../features/dispatch/api/transportsSnapshot';
import { parseConsumables, type ConsumablesSnapshot } from '../../features/tool/api/consumablesSnapshot';
import { parseConfiguration, type ConfigurationSnapshot } from '../../features/tool/api/configurationSnapshot';
import { parseFleet, type FleetSnapshot } from '../../features/fleet/api/fleetSnapshot';
import { parseWorks, type WorksSnapshot } from '../../features/work/api/worksSnapshot';
import { parseWorkWatch, type WorkWatchSnapshot } from '../../features/work/api/workWatch';
import { parseMessages, type MessagesSnapshot } from '../../features/alarm/api/messages';
import { parseSystemStatus, type SystemStatusSnapshot } from '../../features/system/api/systemStatusSnapshot';
import { parseHostLink, type HostLinkSnapshot } from '../../features/system/api/hostLinkSnapshot';
import { parseContainers, type ContainersSnapshot } from '../../features/tool/api/containers';

/**
 * サーバーから届く様子の種類と、その画面の型。
 * 種類の名前は、ハブで受け取る名前（サーバーの ScreenFeed の …Method）と同じ。
 */
export interface SnapshotTypes {
  readonly systemStatus: SystemStatusSnapshot;
  readonly hostLink: HostLinkSnapshot;
  readonly agvs: AgvsSnapshot;
  readonly messages: MessagesSnapshot;
  readonly map: MapSnapshot;
  readonly equipment: EquipmentStatusSnapshot;
  readonly transports: TransportsSnapshot;
  readonly consumables: ConsumablesSnapshot;
  readonly fleet: FleetSnapshot;
  readonly configuration: ConfigurationSnapshot;
  readonly works: WorksSnapshot;
  readonly workWatch: WorkWatchSnapshot;
  readonly containers: ContainersSnapshot;
}

/** サーバーから届く様子の種類。 */
export type SnapshotKind = keyof SnapshotTypes;

/** 様子の種類1つの決まり。 */
export interface SnapshotKindEntry<T> {
  /** 届いた値の形を確かめて、画面の型にする（features の parse…。正しくなければ例外）。 */
  readonly parse: (value: unknown) => T;
  /** 画面に出す名前（「〜の様子を読めなかった」の知らせ）。 */
  readonly label: LocalizedText;
  /** 使えなかったときに、ログに出す様子の名前。 */
  readonly description: string;
}

/**
 * 様子の種類の表。種類を足すときは、ここ（と SnapshotTypes）に1行足す。
 * 受け取り（signalRLink、モック、偽物のつながり）、持ち方（useServer）、知らせ（StaleNotice）は、この表を回す。
 * 並びは、モックが送る順と、画面に「最新ではない」を並べる順。
 */
export const SNAPSHOT_KINDS: { readonly [K in SnapshotKind]: SnapshotKindEntry<SnapshotTypes[K]> } = {
  systemStatus: { parse: parseSystemStatus, label: { ja: '運転状態', en: 'Run status' }, description: '運転状態の様子' },
  hostLink: { parse: parseHostLink, label: { ja: '上位との連携', en: 'Host system link' }, description: '上位システムとの連携の様子' },
  agvs: { parse: parseAgvs, label: { ja: 'AGV', en: 'AGVs' }, description: 'AGV の様子' },
  messages: { parse: parseMessages, label: { ja: 'メッセージ', en: 'Messages' }, description: 'メッセージの様子' },
  map: { parse: parseMap, label: { ja: 'マップ', en: 'Map' }, description: 'マップの様子' },
  equipment: { parse: parseEquipmentStatus, label: { ja: '装置とストッカー', en: 'Devices and stockers' }, description: '装置とステーションの様子' },
  transports: { parse: parseTransports, label: { ja: '搬送の一覧', en: 'Transport list' }, description: '搬送の一覧' },
  consumables: { parse: parseConsumables, label: { ja: '消耗品', en: 'Consumables' }, description: '消耗品の記録' },
  fleet: { parse: parseFleet, label: { ja: 'AGV の登録', en: 'AGV registration' }, description: 'AGV と AGV の種類の登録' },
  configuration: { parse: parseConfiguration, label: { ja: '消耗品の構成', en: 'Consumable configuration' }, description: '消耗品の構成' },
  works: { parse: parseWorks, label: { ja: 'ワーク', en: 'Workpieces' }, description: 'ワークの一覧' },
  workWatch: { parse: parseWorkWatch, label: { ja: 'ワークの見える化', en: 'Workpiece monitoring' }, description: 'ワークの見える化の様子' },
  containers: { parse: parseContainers, label: { ja: '入れ物', en: 'Containers' }, description: '入れ物の一覧' },
};

/** 様子の種類の並び（表の順）。 */
export const snapshotKinds = Object.keys(SNAPSHOT_KINDS) as readonly SnapshotKind[];

/** 種類ごとの受け取り口の名前（agvs なら onAgvs）。 */
export type SnapshotHandlerName<K extends SnapshotKind> = `on${Capitalize<K>}`;

/** 種類ごとの受け取り口（onSystemStatus、onAgvs …）。 */
export type SnapshotHandlers = { readonly [K in SnapshotKind as SnapshotHandlerName<K>]: (snapshot: SnapshotTypes[K]) => void };

/** 様子を受け取る側（種類ごとの受け取り口と、使えなかったことの知らせ）。 */
export type SnapshotReceiver = SnapshotHandlers & {
  /** 届いた様子の形が正しくなくて、使えなかった（前の様子のまま。画面で「最新ではない」と知らせる）。 */
  readonly onUnreadable: (kind: SnapshotKind) => void;
};

/** 種類の受け取り口の名前。 */
export function handlerName<K extends SnapshotKind>(kind: K): SnapshotHandlerName<K> {
  return `on${kind.charAt(0).toUpperCase()}${kind.slice(1)}` as SnapshotHandlerName<K>;
}

/** 種類の受け取り口（種類と様子の型の対応を、ここだけで型に教える）。 */
export function snapshotHandler<K extends SnapshotKind>(handlers: SnapshotHandlers, kind: K): (snapshot: SnapshotTypes[K]) => void {
  return handlers[handlerName(kind)] as (snapshot: SnapshotTypes[K]) => void;
}

/**
 * サーバーと同じ形の値（JSON）を、その種類の parse… に通して、受け取り口へ渡す。
 * 形が正しくなければ使わず（今の様子のまま）、ログに残して、最新ではないことを画面で知らせる。
 */
export function deliverSnapshot<K extends SnapshotKind>(handlers: SnapshotReceiver, kind: K, value: unknown): void {
  const entry: SnapshotKindEntry<SnapshotTypes[K]> = SNAPSHOT_KINDS[kind];
  let snapshot: SnapshotTypes[K];
  try {
    snapshot = entry.parse(value);
  } catch (error) {
    // 英字で始まる名前（AGV …）の前は、ほかの文と同じく1字空ける
    const spacer = /^[A-Za-z]/.test(entry.description) ? ' ' : '';
    console.error(`サーバーから届いた${spacer}${entry.description}を使えませんでした。`, error);
    handlers.onUnreadable(kind);
    return;
  }
  snapshotHandler(handlers, kind)(snapshot);
}
