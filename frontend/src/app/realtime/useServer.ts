import { useEffect, useReducer, useState } from 'react';
import type { ConnectionState, ServerLink, SnapshotKind } from './link';
import type { AgvsSnapshot } from '../../features/fleet/api/agvSnapshots';
import type { MapSnapshot } from '../../features/routing/api/mapSnapshot';
import type { EquipmentStatusSnapshot } from '../../features/tool/api/equipmentStatus';
import type { TransportsSnapshot } from '../../features/dispatch/api/transportsSnapshot';
import type { ConsumablesSnapshot } from '../../features/tool/api/consumablesSnapshot';
import type { ConfigurationSnapshot } from '../../features/tool/api/configurationSnapshot';
import type { FleetSnapshot } from '../../features/fleet/api/fleetSnapshot';
import type { WorksSnapshot } from '../../features/work/api/worksSnapshot';
import type { MessagesSnapshot } from '../../features/alarm/api/messages';
import { receiveStatus, type StatusView } from '../../features/system/systemStatus';
import { receiveSnapshot, type SnapshotInput, type SnapshotView } from '../../shared/realtime/versioned';

/** 画面が持つ、サーバーとのつながりと、届いた様子。 */
export interface ServerView {
  readonly connection: ConnectionState;
  readonly status: StatusView;
  readonly agvs: SnapshotView<AgvsSnapshot>;
  readonly messages: SnapshotView<MessagesSnapshot>;
  readonly map: SnapshotView<MapSnapshot>;
  readonly equipment: SnapshotView<EquipmentStatusSnapshot>;
  readonly transports: SnapshotView<TransportsSnapshot>;
  readonly consumables: SnapshotView<ConsumablesSnapshot>;
  readonly fleet: SnapshotView<FleetSnapshot>;
  readonly configuration: SnapshotView<ConfigurationSnapshot>;
  readonly works: SnapshotView<WorksSnapshot>;
  /** 形が正しくなくて使えず、最新ではない様子の種類（使えなかった順）。その種類の正しい様子が届いたら外す。 */
  readonly unreadable: readonly SnapshotKind[];
}

const initialStatus: StatusView = { kind: 'waiting' };
const initialAgvs: SnapshotView<AgvsSnapshot> = { kind: 'waiting' };
const receiveAgvs = (view: SnapshotView<AgvsSnapshot>, input: SnapshotInput<AgvsSnapshot>) => receiveSnapshot(view, input);
const initialMessages: SnapshotView<MessagesSnapshot> = { kind: 'waiting' };
const receiveMessages = (view: SnapshotView<MessagesSnapshot>, input: SnapshotInput<MessagesSnapshot>) => receiveSnapshot(view, input);
const initialMap: SnapshotView<MapSnapshot> = { kind: 'waiting' };
const receiveMap = (view: SnapshotView<MapSnapshot>, input: SnapshotInput<MapSnapshot>) => receiveSnapshot(view, input);
const initialEquipment: SnapshotView<EquipmentStatusSnapshot> = { kind: 'waiting' };
const receiveEquipment = (view: SnapshotView<EquipmentStatusSnapshot>, input: SnapshotInput<EquipmentStatusSnapshot>) => receiveSnapshot(view, input);
const initialTransports: SnapshotView<TransportsSnapshot> = { kind: 'waiting' };
const receiveTransports = (view: SnapshotView<TransportsSnapshot>, input: SnapshotInput<TransportsSnapshot>) => receiveSnapshot(view, input);
const initialConsumables: SnapshotView<ConsumablesSnapshot> = { kind: 'waiting' };
const receiveConsumables = (view: SnapshotView<ConsumablesSnapshot>, input: SnapshotInput<ConsumablesSnapshot>) => receiveSnapshot(view, input);
const initialFleet: SnapshotView<FleetSnapshot> = { kind: 'waiting' };
const receiveFleet = (view: SnapshotView<FleetSnapshot>, input: SnapshotInput<FleetSnapshot>) => receiveSnapshot(view, input);
const initialConfiguration: SnapshotView<ConfigurationSnapshot> = { kind: 'waiting' };
const receiveConfiguration = (view: SnapshotView<ConfigurationSnapshot>, input: SnapshotInput<ConfigurationSnapshot>) => receiveSnapshot(view, input);
const initialWorks: SnapshotView<WorksSnapshot> = { kind: 'waiting' };
const receiveWorks = (view: SnapshotView<WorksSnapshot>, input: SnapshotInput<WorksSnapshot>) => receiveSnapshot(view, input);

/**
 * サーバーとつなぎ、つながりの様子と、届いた様子（運転状態、AGV、メッセージ、マップ）を持つ。部品を消したら切る。
 * 切れたら最後の様子を古いものにし、つなぎ直したら届いた様子で差し替える（systemStatus.ts の receiveStatus）。
 */
export function useServer(link: ServerLink | null): ServerView {
  const [connection, setConnection] = useState<ConnectionState>('connecting');
  const [status, dispatch] = useReducer(receiveStatus, initialStatus);
  const [agvs, dispatchAgvs] = useReducer(receiveAgvs, initialAgvs);
  const [messages, dispatchMessages] = useReducer(receiveMessages, initialMessages);
  const [map, dispatchMap] = useReducer(receiveMap, initialMap);
  const [equipment, dispatchEquipment] = useReducer(receiveEquipment, initialEquipment);
  const [transports, dispatchTransports] = useReducer(receiveTransports, initialTransports);
  const [consumables, dispatchConsumables] = useReducer(receiveConsumables, initialConsumables);
  const [fleet, dispatchFleet] = useReducer(receiveFleet, initialFleet);
  const [configuration, dispatchConfiguration] = useReducer(receiveConfiguration, initialConfiguration);
  const [works, dispatchWorks] = useReducer(receiveWorks, initialWorks);
  const [unreadable, setUnreadable] = useState<readonly SnapshotKind[]>([]);

  useEffect(() => {
    // 正しい様子が届いたら、その種類を「最新ではない」から外す
    const fresh = (kind: SnapshotKind) => setUnreadable((kinds) => (kinds.includes(kind) ? kinds.filter((k) => k !== kind) : kinds));
    return link?.connect({
        onConnection: (state) => {
          setConnection(state);
          if (state !== 'connected') {
            dispatch({ type: 'disconnected' });
            dispatchAgvs({ type: 'disconnected' });
            dispatchMessages({ type: 'disconnected' });
            dispatchMap({ type: 'disconnected' });
            dispatchEquipment({ type: 'disconnected' });
            dispatchTransports({ type: 'disconnected' });
            dispatchConsumables({ type: 'disconnected' });
            dispatchFleet({ type: 'disconnected' });
            dispatchConfiguration({ type: 'disconnected' });
            dispatchWorks({ type: 'disconnected' });
          }
        },
        onSystemStatus: (snapshot) => {
          fresh('systemStatus');
          dispatch({ type: 'snapshot', snapshot });
        },
        onAgvs: (snapshot) => {
          fresh('agvs');
          dispatchAgvs({ type: 'snapshot', snapshot });
        },
        onMessages: (snapshot) => {
          fresh('messages');
          dispatchMessages({ type: 'snapshot', snapshot });
        },
        onMap: (snapshot) => {
          fresh('map');
          dispatchMap({ type: 'snapshot', snapshot });
        },
        onEquipment: (snapshot) => {
          fresh('equipment');
          dispatchEquipment({ type: 'snapshot', snapshot });
        },
        onTransports: (snapshot) => {
          fresh('transports');
          dispatchTransports({ type: 'snapshot', snapshot });
        },
        onConsumables: (snapshot) => {
          fresh('consumables');
          dispatchConsumables({ type: 'snapshot', snapshot });
        },
        onFleet: (snapshot) => {
          fresh('fleet');
          dispatchFleet({ type: 'snapshot', snapshot });
        },
        onConfiguration: (snapshot) => {
          fresh('configuration');
          dispatchConfiguration({ type: 'snapshot', snapshot });
        },
        onWorks: (snapshot) => {
          fresh('works');
          dispatchWorks({ type: 'snapshot', snapshot });
        },
        onUnreadable: (kind) => setUnreadable((kinds) => (kinds.includes(kind) ? kinds : [...kinds, kind])),
      });
  }, [link]);

  return { connection, status, agvs, messages, map, equipment, transports, consumables, fleet, configuration, works, unreadable };
}
