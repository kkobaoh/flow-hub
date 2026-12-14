import { describe, expect, it } from 'vitest';
import { SNAPSHOT_KINDS, snapshotKinds } from '../../realtime/snapshotKinds';
import { snapshotsOf } from './mockSnapshots';
import { createMockWorld } from './mockWorld';

/** 項目を取り出す（JSON の形のまま確かめるため）。 */
const at = (value: unknown, ...path: (string | number)[]): unknown => path.reduce<unknown>((v, key) => (v as Record<string | number, unknown>)[key], value);

describe('snapshotsOf（見本の世界から、サーバーと同じ形の様子の JSON を作る）', () => {
  it.each(['integrated', 'standard', 'standardDisconnected', 'connected'] as const)('どの種類も、JSON のまま（日時は文字列）で、その種類の parse… を通る（%s の見本）', (host) => {
    const wire = snapshotsOf(createMockWorld(host), 1);

    for (const kind of snapshotKinds) {
      expect(JSON.parse(JSON.stringify(wire[kind]))).toEqual(wire[kind]);
      expect(() => SNAPSHOT_KINDS[kind].parse(wire[kind])).not.toThrow();
    }
  });

  it('コネクテッドの見える化は、サーバーと同じ項目の名前で作る', () => {
    const wire = snapshotsOf(createMockWorld('connected'), 1);

    expect(Object.keys(at(wire.workWatch, 'devices', 0) as object)).toEqual(['serialNumber', 'signals', 'accepting', 'processing', 'finished', 'expectedFinishAt', 'pickupWaits']);
    expect(Object.keys(at(wire.workWatch, 'devices', 0, 'pickupWaits') as object)).toEqual(['todayCount', 'todayAverageSeconds', 'latestSeconds', 'latestAt']);
    expect(Object.keys(at(wire.workWatch, 'waiting', 0) as object)).toEqual(['commandId', 'workId', 'source', 'destination', 'reason']);
    expect(Object.keys(at(wire.workWatch, 'prepositions', 0) as object)).toEqual(['deviceSerialNumber', 'agv', 'workId', 'expectedFinishAt', 'finishedAt']);
  });

  it('サーバーと同じ項目の名前で作る（AGV や装置はシリアルナンバー、ワークは進み具合）', () => {
    const wire = snapshotsOf(createMockWorld(), 1);

    expect(at(wire.agvs, 'agvs', 0, 'serialNumber')).toBe('AG0001');
    expect(at(wire.agvs, 'agvs', 0, 'waiting')).toEqual({ kind: 'turn', agvSerialNumber: 'AG0002', panel: 'P4' });
    expect(at(wire.equipment, 'devices', 0, 'serialNumber')).toBe('AA0001');
    expect(at(wire.transports, 'transports', 1, 'agvSerialNumber')).toBe('AG0002');
    expect(at(wire.consumables, 'consumables', 0, 'location')).toEqual({ kind: 'station', stationSerialNumber: 'ST0001' });
    expect(at(wire.fleet, 'agvs', 0, 'serialNumber')).toBe('AG0001');
    expect(at(wire.configuration, 'processTypes')).toEqual(['drill']);
    expect(at(wire.works, 'works', 0, 'stage')).toBe('designated');
    expect(typeof at(wire.messages, 'messages', 0, 'at')).toBe('string');
  });

  it('すべての種類に、同じ番号を付ける', () => {
    const wire = snapshotsOf(createMockWorld(), 7);

    expect(snapshotKinds.map((kind) => at(wire[kind], 'version'))).toEqual(snapshotKinds.map(() => 7));
  });
});
