import { describe, expect, it } from 'vitest';
import { SNAPSHOT_KINDS, snapshotKinds } from '../../realtime/snapshotKinds';
import { snapshotsOf } from './mockSnapshots';
import { createMockWorld, type MockWorld } from './mockWorld';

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

    expect(Object.keys(at(wire.workWatch, 'devices', 0) as object)).toEqual(['serialNumber', 'acceptSignals', 'finishSignals', 'accepting', 'processing', 'finished', 'expectedFinishAt', 'pickupWaits']);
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

  it.each(['standard', 'standardDisconnected', 'connected'] as const)('ワークの搬送が上位と連携している見本（%s）は、サーバーと同じく、ワークの中身を送らない', (host) => {
    const wire = snapshotsOf(createMockWorld(host), 1);
    const works = at(wire.works, 'works') as Record<string, unknown>[];

    expect(works.length).toBeGreaterThan(0);
    for (const w of works) {
      expect([w.stage, w.recipe, w.size, w.priority, w.completedSteps, w.totalSteps]).toEqual(['heldByHost', null, null, null, 0, 0]);
    }
    // 装置の上は、場所だけ（加工の段階を送らない）
    expect(works.flatMap((w) => ((w.location as { kind: string }).kind === 'device' ? [(w.location as { phase: string }).phase] : []))).toEqual(works.filter((w) => (w.location as { kind: string }).kind === 'device').map(() => 'notTracked'));
    expect([at(wire.works, 'recipes'), at(wire.works, 'sizes'), at(wire.works, 'designationSource'), at(wire.works, 'contentsHeldByHost')]).toEqual([[], [], 'heldByHost', true]);
    expect(at(wire.works, 'screenDesignation')).toBe('byHost');
    expect([at(wire.hostLink, 'workHost'), at(wire.hostLink, 'stoppedBy')]).toEqual(['none', 'none']);
    expect(at(wire.works, 'loaders')).toEqual(['LD0001']);
    expect([at(wire.configuration, 'recipes'), at(wire.configuration, 'workDesignationSource')]).toEqual([[], 'heldByHost']);
    expect((at(wire.configuration, 'deviceWorkSettings') as unknown[]).length).toBeGreaterThan(0);
  });

  it('ワークの搬送が上位と連携している見本の、ワークの搬送は、ワークの ID だけを送る（中身を上位が持つ印を付ける）', () => {
    const wire = snapshotsOf(createMockWorld('standard'), 1);
    const transports = at(wire.transports, 'transports') as { id: number; work: unknown; hostRequested: boolean }[];

    expect(transports.find((t) => t.id === 21)).toMatchObject({ hostRequested: true, work: { id: 'W-0201', recipe: null, completedSteps: 0, totalSteps: 0, contentsHeldByHost: true } });
  });

  it('画面からの入庫の指定の扱いは、サーバーと同じ決まり：もとが「上位」なら、上位とつながっているあいだだけ上位に任せ、つながないか切れていれば、画面で指定できる', () => {
    const cell = createMockWorld('cell');
    const sent = (world: MockWorld) => at(snapshotsOf(world, 1).works, 'screenDesignation');

    expect(sent(cell)).toBe('byHost');
    expect(sent(createMockWorld('cellDisconnected'))).toBe('standingIn');
    expect(sent({ ...createMockWorld(), workDesignationSource: 'upstream' })).toBe('standingIn');
    expect(sent({ ...cell, workDesignationSource: 'screen' })).toBe('onScreen');
  });

  it('上位とつなぐインテグレーテッドの見本は、つないでいること、だれが運転を止めたか、入庫の前の指定を送る', () => {
    const wire = snapshotsOf(createMockWorld('cell'), 1);

    expect(wire.hostLink).toMatchObject({ workHost: 'linked', stoppedBy: 'screen', workLinked: false, workCellLinked: true, sendsReports: true });
    expect(at(wire.works, 'pendingDesignations')).toMatchObject([{ work: 'W-0302', recipe: 'R-STD' }]);
    expect(at(wire.works, 'contentsHeldByHost')).toBe(false);
  });

  it('インテグレーテッドの見本は、今までどおり、ワークの中身を送る（印は false）', () => {
    const wire = snapshotsOf(createMockWorld(), 1);

    expect(at(wire.works, 'contentsHeldByHost')).toBe(false);
    expect(at(wire.works, 'designationSource')).toBe('screen');
    expect(at(wire.works, 'screenDesignation')).toBe('onScreen');
    expect([at(wire.hostLink, 'workHost'), at(wire.hostLink, 'stoppedBy')]).toEqual(['none', 'none']);
    expect(at(wire.works, 'recipes')).toEqual(['R-STD']);
    expect(at(wire.works, 'works', 1, 'location')).toEqual({ kind: 'device', device: 'BB0001', phase: 'needsCheck' });
    expect(at(wire.configuration, 'workDesignationSource')).toBe('screen');
    expect(at(wire.configuration, 'upstreamDesignation')).toBe('noHostLink'); // 上位とつながない見本なので、「上位」は選べない
  });

  it('上位とつなぐ見本では、入庫の指定をするもとに「上位」を選べる', () => {
    expect(at(snapshotsOf(createMockWorld('standard'), 1).configuration, 'upstreamDesignation')).toBe('selectable');
  });

  it('すべての種類に、同じ番号を付ける', () => {
    const wire = snapshotsOf(createMockWorld(), 7);

    expect(snapshotKinds.map((kind) => at(wire[kind], 'version'))).toEqual(snapshotKinds.map(() => 7));
  });
});
