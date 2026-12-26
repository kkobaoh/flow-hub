import { useMemo } from 'react';
import { toTransports } from '../../features/dispatch/api/transportsSnapshot';
import { withPrepositions } from '../../features/fleet/agvPlacement';
import { mapOverlays, toAgvDetails } from '../../features/fleet/api/agvSnapshots';
import type { MapLayout } from '../../features/routing/model';
import { hostLinkIndicator } from '../../features/system/hostLink';
import { toHit, toRecord } from '../../features/tool/api/consumablesSnapshot';
import { equipmentDetails } from '../../features/tool/equipmentDetails';
import { deviceInsideOf, stationInventoryOf } from '../../features/tool/inside';
import { workWatchOf } from '../../features/work/api/workWatch';
import { snapshotOf } from '../../shared/realtime/versioned';
import type { ServerView } from '../realtime/useServer';

/** マップが届くまで、またはまだ公開されていないときのマップ（パネルがない）。 */
const EMPTY_LAYOUT: MapLayout = { panelSizeMm: 1000, panels: [], connections: [] };

/** サーバーから届いた様子を、画面の引数の形に直す（まだ届いていないものは、ないものとする）。 */
export function useScreenData(server: ServerView) {
  // 上位システムとの連携（今のモードと、上位との通信の様子）。画面の頭に出す
  const hostLink = useMemo(() => hostLinkIndicator(server.hostLink), [server.hostLink]);
  // ワークのコネクテッドの見える化（装置の様子、待たせている上位の頼み、先回りの AGV）。コネクテッドでなければ（届くまでも）、何もない
  const workWatch = useMemo(() => workWatchOf(server.workWatch), [server.workWatch]);
  // マップの画面は、サーバーから届いた公開中のマップを描く（届くまでは、まだない）
  const map = snapshotOf(server.map);
  const layout = map?.layout ?? EMPTY_LAYOUT;
  const equipmentStatus = snapshotOf(server.equipment);
  const equipment = useMemo(() => equipmentDetails(map?.equipment ?? [], equipmentStatus, workWatch), [map, equipmentStatus, workWatch]);
  // 装置とストッカー、ステーションの在庫の画面も、届いた装置とステーションの様子から出す
  const deviceInsides = useMemo(() => equipmentStatus?.devices.map(deviceInsideOf) ?? [], [equipmentStatus]);
  const stationInventories = useMemo(() => equipmentStatus?.stations.map(stationInventoryOf) ?? [], [equipmentStatus]);
  // 消耗品の検索と、マップの「消耗品を探す」も、届いた消耗品の記録から出す
  const consumables = snapshotOf(server.consumables)?.consumables;
  const records = useMemo(() => consumables?.map(toRecord) ?? [], [consumables]);
  const hits = useMemo(() => consumables?.map(toHit) ?? [], [consumables]);
  const transports = snapshotOf(server.transports)?.transports;
  const transportList = useMemo(() => (transports === undefined ? [] : toTransports(transports)), [transports]);
  // AGV は、届いた様子を、描いているマップに合わせて使う。
  // 先回りで寄せている AGV（ワークのコネクテッド）には、どの装置のためかを付ける（AGV の様子には入っていないので、ID で突き合わせる）
  const agvStates = snapshotOf(server.agvs)?.agvs;
  const agvs = useMemo(() => (agvStates === undefined ? [] : withPrepositions(toAgvDetails(agvStates, layout), workWatch.prepositions)), [agvStates, layout, workWatch.prepositions]);
  // 予約しているパネルと走る予定の経路も、AGV の様子から描く
  const overlays = useMemo(() => (agvStates === undefined ? { reservedPanels: [], routes: [] } : mapOverlays(agvStates, layout)), [agvStates, layout]);

  return { hostLink, workWatch, map, layout, equipmentStatus, equipment, deviceInsides, stationInventories, records, hits, transportList, agvs, overlays };
}

export type ScreenData = ReturnType<typeof useScreenData>;
