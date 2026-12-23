import { describe, expect, it } from 'vitest';
import { parseEquipmentStatus } from './equipmentStatus';

const held = { id: 'T-1', variety: 'DR-5', condition: 'new', mismatched: false, discardRequested: false, recovery: { state: 'none', reason: null } };
const device = {
  serialNumber: 'AA0001',
  panel: 'D1',
  shortage: 2,
  collectWaiting: 1,
  mismatchedSlots: [{ stocker: 1, slot: 3 }],
  setupErrors: ['DR-8'],
  stocker: [
    { variety: 'DR-5', target: 2, have: 1, priority: 1 },
    { variety: 'DR-6', target: 1, have: 1, priority: null },
  ],
  slots: { total: 10, free: 7, delivering: 1 },
  processing: [{ ...held, id: 'T-0', condition: 'used' }],
  stockerSlots: [
    { stocker: 1, slot: 1, consumable: held },
    { stocker: 1, slot: 2, consumable: null },
    { stocker: 1, slot: 3, consumable: { ...held, id: 'X-9', variety: null, condition: null, mismatched: true, recovery: { state: 'needed', reason: 'mismatch' } } },
  ],
  handover: [],
};
const station = {
  serialNumber: 'ST0001',
  panel: 'ST',
  needsCheck: 1,
  replenishWaiting: 2,
  stock: [{ variety: 'DR-5', available: 3, reserved: 1, replenishWaiting: 2 }],
  items: [
    { id: 'T-3', variety: 'DR-5', condition: 'new', arrivedAt: '2026-11-25T09:30:00+00:00', state: { kind: 'reserved', deviceSerialNumber: 'AA0001', reason: null } },
    { id: 'X-1', variety: null, condition: null, arrivedAt: '2026-11-25T08:12:00+00:00', state: { kind: 'needsCheck', deviceSerialNumber: null, reason: 'unregisteredId', shipmentRequested: true } },
  ],
};
const snapshot = { version: 4, devices: [device], stations: [station], varieties: ['DR-5', 'DR-6'], revisions: { stocker: 'b-1' } };

describe('parseEquipmentStatus', () => {
  it('サーバーから届いた装置とステーションの様子を、型にする', () => {
    const parsed = parseEquipmentStatus(snapshot);

    expect(parsed.version).toBe(4);
    expect(parsed.varieties).toEqual(['DR-5', 'DR-6']);
    expect(parsed.revisions).toEqual({ stocker: 'b-1' });
    const [dev] = parsed.devices;
    expect(dev).toMatchObject({ id: 'AA0001', panel: 'D1', shortage: 2, stocker: device.stocker, slots: device.slots });
    expect(dev?.processing).toEqual([{ id: 'T-0', variety: 'DR-5', condition: 'used', mismatched: false, discardRequested: false, recovery: { state: 'none' } }]);
    expect(dev?.stockerSlots).toEqual([
      { stocker: 1, slot: 1, consumable: { id: 'T-1', variety: 'DR-5', condition: 'new', mismatched: false, discardRequested: false, recovery: { state: 'none' } } },
      { stocker: 1, slot: 2, consumable: null },
      { stocker: 1, slot: 3, consumable: { id: 'X-9', variety: null, condition: null, mismatched: true, discardRequested: false, recovery: { state: 'needed', reason: 'mismatch' } } },
    ]);
    const [st] = parsed.stations;
    expect(st).toMatchObject({ id: 'ST0001', panel: 'ST', needsCheck: 1, stock: station.stock });
    expect(st?.items).toEqual([
      { id: 'T-3', variety: 'DR-5', condition: 'new', arrivedAt: new Date('2026-11-25T09:30:00Z'), state: { kind: 'reserved', device: 'AA0001' } },
      { id: 'X-1', variety: null, condition: null, arrivedAt: new Date('2026-11-25T08:12:00Z'), state: { kind: 'needsCheck', reason: 'unregisteredId', shipmentRequested: true } },
    ]);
  });

  it('プレートの置き場所と、ステーションの空のプレートと頼んでいるプレートを型にする', () => {
    const plated = {
      ...device,
      platePlaces: [
        { place: 1, counts: [{ variety: 'DB-1', count: 2 }], priority: 1, plate: { kind: 'placed', request: null, stationSerialNumber: null, stage: null, consumables: [held], plateType: 'PL', recovery: { state: 'requested', reason: 'allDiscarded', transport: 22, waitingForProcessing: false } } },
        { place: 2, counts: [], priority: null, plate: { kind: 'requested', request: 3, stationSerialNumber: 'ST0002', stage: 'accepted', consumables: [], plateType: null, recovery: null } },
        { place: 3, counts: [], priority: null, plate: { kind: 'placed', request: null, stationSerialNumber: null, stage: null, consumables: [], plateType: 'PL', recovery: { state: 'decided', reason: 'deviceInstruction', transport: null, waitingForProcessing: true } } },
        { place: 4, counts: [], priority: null, plate: { kind: 'none', request: null, stationSerialNumber: null, stage: null, consumables: [], plateType: null, recovery: null } },
      ],
    };
    const plateStation = {
      ...station,
      emptyPlates: [{ plateType: 'PL', count: 3 }],
      plateRequests: [{ request: 3, deviceSerialNumber: 'AA0001', place: 2, contents: [{ variety: 'DB-1', count: 2 }], stage: 'requested', requestedAt: '2026-12-05T09:00:00+00:00', unanswered: true }],
    };

    const parsed = parseEquipmentStatus({ ...snapshot, devices: [plated], stations: [plateStation] });

    expect(parsed.devices[0]?.platePlaces).toEqual([
      {
        place: 1,
        counts: [{ variety: 'DB-1', count: 2 }],
        priority: 1,
        plate: {
          kind: 'placed',
          plateType: 'PL',
          consumables: [{ id: 'T-1', variety: 'DR-5', condition: 'new', mismatched: false, discardRequested: false, recovery: { state: 'none' } }],
          recovery: { state: 'requested', reason: 'allDiscarded', transport: 22 },
        },
      },
      { place: 2, counts: [], priority: null, plate: { kind: 'requested', request: 3, station: 'ST0002', stage: 'accepted' } },
      { place: 3, counts: [], priority: null, plate: { kind: 'placed', plateType: 'PL', consumables: [], recovery: { state: 'decided', reason: 'deviceInstruction', waitingForProcessing: true } } },
      { place: 4, counts: [], priority: null, plate: { kind: 'none' } },
    ]);
    expect(parsed.stations[0]?.emptyPlates).toEqual([{ plateType: 'PL', count: 3 }]);
    expect(parsed.stations[0]?.plateRequests).toEqual([
      { request: 3, device: 'AA0001', place: 2, contents: [{ variety: 'DB-1', count: 2 }], stage: 'requested', requestedAt: new Date('2026-12-05T09:00:00Z'), unanswered: true },
    ]);
  });

  it('確かめてくださいの置き場所は needsCheck を付け、そうでなければ付けない', () => {
    const none = { kind: 'none', request: null, stationSerialNumber: null, stage: null, consumables: [], plateType: null, recovery: null };
    const plated = {
      ...device,
      platePlaces: [
        { place: 1, counts: [], priority: null, plate: none, needsCheck: true },
        { place: 2, counts: [], priority: null, plate: none, needsCheck: false },
      ],
    };

    const parsed = parseEquipmentStatus({ ...snapshot, devices: [plated] });

    expect(parsed.devices[0]?.platePlaces[0]?.needsCheck).toBe(true);
    expect(parsed.devices[0]?.platePlaces[1]).not.toHaveProperty('needsCheck');
    expect(() => parseEquipmentStatus({ ...snapshot, devices: [{ ...plated, platePlaces: [{ ...plated.platePlaces[0], needsCheck: 'yes' }] }] })).toThrow(TypeError);
  });

  it('プレートの項目がない古い形でも読み、なしとして扱う', () => {
    const parsed = parseEquipmentStatus(snapshot);

    expect(parsed.devices[0]?.platePlaces).toEqual([]);
    expect(parsed.stations[0]?.emptyPlates).toEqual([]);
    expect(parsed.stations[0]?.plateRequests).toEqual([]);
  });

  const withItem = (item: Record<string, unknown>) => ({ ...snapshot, stations: [{ ...station, items: [{ ...station.items[0], ...item }] }] });
  const withHeld = (consumable: Record<string, unknown>) => ({ ...snapshot, devices: [{ ...device, stockerSlots: [{ stocker: 1, slot: 1, consumable: { ...held, ...consumable } }] }] });

  it.each([
    ['装置の並びがない', { version: 1, stations: [], varieties: [] }],
    ['品種の並びがない', { version: 1, devices: [], stations: [] }],
    ['ストッカーの設定の版がない', { ...snapshot, revisions: {} }],
    ['数が負', { ...snapshot, devices: [{ ...device, shortage: -1 }] }],
    ['スロットの番号が 0', { ...snapshot, devices: [{ ...device, mismatchedSlots: [{ stocker: 1, slot: 0 }] }] }],
    ['品種が空', { ...snapshot, devices: [{ ...device, setupErrors: [''] }] }],
    ['優先度が 0', { ...snapshot, devices: [{ ...device, stocker: [{ variety: 'DR-5', target: 2, have: 1, priority: 0 }] }] }],
    ['優先度がない', { ...snapshot, devices: [{ ...device, stocker: [{ variety: 'DR-5', target: 2, have: 1 }] }] }],
    ['ステーションのシリアルナンバーがない', { ...snapshot, stations: [{ ...station, serialNumber: '' }] }],
    ['知らない新品・中古品', withHeld({ condition: 'broken' })],
    ['知らない回収の様子', withHeld({ recovery: { state: 'maybe' } })],
    ['回収が要るのにわけがない', withHeld({ recovery: { state: 'needed', reason: null } })],
    ['入庫した日時が読めない', withItem({ arrivedAt: 'きのう' })],
    ['知らない状態', withItem({ state: { kind: 'lost' } })],
    ['届ける予約の装置がない', withItem({ state: { kind: 'reserved', deviceSerialNumber: null } })],
    ['知らない要確認のわけ', withItem({ state: { kind: 'needsCheck', reason: 'why', shipmentRequested: true } })],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseEquipmentStatus(value)).toThrow();
  });
});
