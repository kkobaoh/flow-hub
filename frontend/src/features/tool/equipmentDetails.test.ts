import { describe, expect, it } from 'vitest';
import { panelId } from '../routing/model';
import type { DeviceStatus, EquipmentStatusSnapshot, StationStatus } from './api/equipmentStatus';
import { equipmentId, type EquipmentOnMap } from './equipment';
import { equipmentDetails } from './equipmentDetails';
import { EMPTY_WORK_WATCH } from '../work/api/workWatch';
import { equipmentRevisions } from '../../testing/revisions';

const onMap = (id: string, kind: 'device' | 'station', panel: string): EquipmentOnMap => ({
  id: equipmentId(id),
  kind,
  panel: panelId(panel),
  outlineMm: { x: 10, y: 20, width: 30, height: 40 },
  attentions: [],
});

const device: DeviceStatus = {
  id: 'AA0001',
  panel: 'D1',
  shortage: 2,
  collectWaiting: 1,
  mismatchedSlots: [{ stocker: 1, slot: 3 }],
  setupErrors: ['DR-8', 'DR-9'],
  stocker: [{ variety: 'DR-5', target: 2, have: 1, priority: null }],
  slots: { total: 10, free: 7, delivering: 1 },
  processing: [],
  stockerSlots: [],
  handover: [],
  platePlaces: [],
};
const station: StationStatus = { id: 'ST0001', panel: 'ST', needsCheck: 1, replenishWaiting: 2, stock: [{ variety: 'DR-5', available: 3, reserved: 0, replenishWaiting: 2 }], items: [], emptyPlates: [], plateRequests: [] };
const statuses = (devices: DeviceStatus[], stations: StationStatus[]): EquipmentStatusSnapshot => ({ revisions: equipmentRevisions, version: 1, devices, stations, varieties: [] });

describe('equipmentDetails（マップに描き、カードに出す装置とステーション）', () => {
  it('位置と外形はマップの、気をつけることと中身は装置の様子のものを使う', () => {
    const [dev] = equipmentDetails([onMap('AA0001', 'device', 'D1')], statuses([device], []));

    expect(dev).toMatchObject({
      id: 'AA0001',
      panel: 'D1',
      outlineMm: { x: 10, y: 20, width: 30, height: 40 },
      attentions: [
        { kind: 'shortage', count: 2 },
        { kind: 'collectWaiting', count: 1 },
        { kind: 'idMismatch', count: 1 },
        { kind: 'setupError', count: 2 },
      ],
      stocker: [{ variety: 'DR-5', target: 2, have: 1, priority: null }],
      slots: { total: 10, free: 7, delivering: 1 },
    });
    expect(dev?.details.idMismatch).toContain('ストッカー1 のスロット3');
    expect(dev?.details.setupError).toContain('DR-8、DR-9');
  });

  it('数が 0 の気をつけることは出さない', () => {
    const quiet = { ...device, shortage: 0, collectWaiting: 0, mismatchedSlots: [], setupErrors: [] };

    expect(equipmentDetails([onMap('AA0001', 'device', 'D1')], statuses([quiet], []))[0]?.attentions).toEqual([]);
  });

  it('ステーションは、要確認と補充待ちと品種ごとの数を出す', () => {
    const [st] = equipmentDetails([onMap('ST0001', 'station', 'ST')], statuses([], [station]));

    expect(st).toMatchObject({
      kind: 'station',
      attentions: [
        { kind: 'needsCheck', count: 1 },
        { kind: 'replenishWaiting', count: 2 },
      ],
      stock: [{ variety: 'DR-5', available: 3, reserved: 0, replenishWaiting: 2 }],
    });
  });

  describe('ワークのコネクテッドの見える化', () => {
    const watched = {
      serialNumber: 'AA0001',
      acceptSignals: 'heard',
      finishSignals: 'heard',
      accepting: true,
      processing: ['W-1'],
      finished: ['W-2', 'W-3'],
      expectedFinishAt: null,
      pickupWaits: { todayCount: 0, todayAverageSeconds: null, latest: null },
    } as const;
    const preposition = { deviceSerialNumber: 'AA0001', agv: 'AG0002', workId: 'W-1', basis: { kind: 'forecast', expectedFinishAt: new Date('2026-12-15T01:00:00Z') } } as const;
    const watch = { ...EMPTY_WORK_WATCH, devices: [watched], prepositions: [preposition] };

    it('様子のある装置には、装置の様子と先回りの AGV、マップに出す札を付ける', () => {
      const [aa1, bb1, st] = equipmentDetails([onMap('AA0001', 'device', 'D1'), onMap('BB0001', 'device', 'D2'), onMap('ST0001', 'station', 'ST')], statuses([device], [station]), watch);

      expect(aa1).toMatchObject({ work: { device: watched, preposition }, conditionTags: ['受け入れできる', '加工中', '取り待ち 2'] });
      // 様子のない装置と、ステーションには、何も足さない
      expect(bb1).not.toHaveProperty('work');
      expect(bb1).not.toHaveProperty('conditionTags');
      expect(st).not.toHaveProperty('conditionTags');
    });

    it('消耗品の様子がまだ届いていない装置にも付ける。先回りがなければ null', () => {
      const [aa1] = equipmentDetails([onMap('AA0001', 'device', 'D1')], null, { ...watch, prepositions: [] });

      expect(aa1).toMatchObject({ work: { device: watched, preposition: null }, stocker: [] });
    });

    it('見える化がなければ（コネクテッドでない）、今までと同じ', () => {
      expect(equipmentDetails([onMap('AA0001', 'device', 'D1')], statuses([device], []), EMPTY_WORK_WATCH)).toEqual(equipmentDetails([onMap('AA0001', 'device', 'D1')], statuses([device], [])));
    });
  });

  it('様子がまだ届いていない装置とステーションは、中身を空にする', () => {
    const [dev, st] = equipmentDetails([onMap('JJ0001', 'device', 'D1'), onMap('ST0001', 'station', 'ST')], null);

    expect(dev).toMatchObject({ kind: 'device', attentions: [], stocker: [], slots: { total: 0, free: 0, delivering: 0 }, details: {} });
    expect(st).toMatchObject({ kind: 'station', attentions: [], stock: [], details: {} });
  });
});
