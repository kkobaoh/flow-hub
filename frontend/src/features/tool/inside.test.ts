import { describe, expect, it } from 'vitest';
import type { DeviceStatus, HeldStatus, StationStatus } from './api/equipmentStatus';
import { deviceInsideOf, stationInventoryOf } from './inside';

const held = (more: Partial<HeldStatus> = {}): HeldStatus => ({
  id: 'T-1',
  variety: 'DR-5',
  condition: 'new',
  mismatched: false,
  discardRequested: false,
  recovery: { state: 'none' },
  ...more,
});

const device = (more: Partial<DeviceStatus> = {}): DeviceStatus => ({
  id: 'AA0001',
  panel: 'D1',
  shortage: 0,
  collectWaiting: 0,
  mismatchedSlots: [],
  setupErrors: [],
  stocker: [],
  slots: { total: 0, free: 0, delivering: 0 },
  processing: [],
  stockerSlots: [],
  handover: [],
  platePlaces: [],
  ...more,
});

describe('deviceInsideOf（装置とストッカーの画面に出す、装置の中）', () => {
  it('スロットはストッカーごとにまとめ、ある消耗品か空きを出す', () => {
    const inside = deviceInsideOf(
      device({
        stockerSlots: [
          { stocker: 1, slot: 1, consumable: held() },
          { stocker: 1, slot: 2, consumable: null },
          { stocker: 2, slot: 1, consumable: held({ id: 'T-2', condition: 'used' }) },
        ],
      }),
    );

    expect(inside).toMatchObject({ id: 'AA0001', panel: 'D1' });
    expect(inside.stockers).toEqual([
      {
        name: 'ストッカー1',
        layout: 'slots',
        slots: [
          { number: 1, content: { kind: 'held', consumable: { id: 'T-1', variety: 'DR-5', note: '新品', tone: 'normal' } } },
          { number: 2, content: { kind: 'empty' } },
        ],
      },
      { name: 'ストッカー2', layout: 'slots', slots: [{ number: 1, content: { kind: 'held', consumable: { id: 'T-2', variety: 'DR-5', note: '中古品', tone: 'normal' } } }] },
    ]);
  });

  it.each([
    [held({ recovery: { state: 'needed', reason: 'notInSetting' } }), '新品・回収する（設定にない）', 'collect'],
    [held({ recovery: { state: 'needed', reason: 'surplus' } }), '新品・回収する（設定より多い）', 'collect'],
    [held({ condition: 'used', discardRequested: true, recovery: { state: 'needed', reason: 'discard' } }), '中古品・回収する（廃棄）', 'collect'],
    [held({ condition: 'used', discardRequested: true, recovery: { state: 'requested' } }), '中古品・回収を頼んだ（廃棄）', 'collect'],
    [held({ recovery: { state: 'requested' } }), '新品・回収を頼んだ', 'collect'],
    [held({ variety: null, condition: null, mismatched: true, recovery: { state: 'needed', reason: 'mismatch' } }), 'ID が食い違った。回収を待っている', 'blocked'],
    [held({ variety: null, condition: null, mismatched: true, recovery: { state: 'requested' } }), 'ID が食い違った。回収を頼んだ', 'blocked'],
  ] as const)('回収するものと食い違ったものは、わけを書いて目立たせる（%#）', (h, note, tone) => {
    const [stocker] = deviceInsideOf(device({ stockerSlots: [{ stocker: 1, slot: 1, consumable: h }] })).stockers;

    expect(stocker?.layout === 'slots' && stocker.slots[0]?.content).toMatchObject({ kind: 'held', consumable: { note, tone } });
  });

  it('品種がわからないものは「不明な消耗品」と出す', () => {
    const [stocker] = deviceInsideOf(device({ stockerSlots: [{ stocker: 1, slot: 1, consumable: held({ variety: null, condition: null }) }] })).stockers;

    expect(stocker?.layout === 'slots' && stocker.slots[0]?.content).toMatchObject({ consumable: { variety: '不明な消耗品', note: '状態は不明' } });
  });

  it('加工部と受け渡し部にあるものも出す', () => {
    const inside = deviceInsideOf(device({ processing: [held({ condition: 'used' })], handover: [held({ id: 'T-3' })] }));

    expect(inside.processing).toEqual([{ id: 'T-1', variety: 'DR-5', note: '中古品・加工部に取り込み中', tone: 'normal' }]);
    expect(inside.handover).toEqual([{ id: 'T-3', variety: 'DR-5', note: '新品・受け渡し部にある', tone: 'normal' }]);
  });

  it('プレートの置き場所は、置き場所ごとにプレートの種類と載っているものと様子を出す', () => {
    const inside = deviceInsideOf(
      device({
        platePlaces: [
          { place: 1, counts: [{ variety: 'DB-1', count: 2 }], priority: 1, plate: { kind: 'placed', plateType: 'PL', consumables: [held({ id: 'C-1' }), held({ id: 'C-2', condition: 'used', discardRequested: true })], recovery: { state: 'none' } } },
          { place: 2, counts: [{ variety: 'DB-1', count: 2 }], priority: null, plate: { kind: 'requested', request: 3, station: 'ST0002', stage: 'accepted' } },
          { place: 3, counts: [], priority: null, plate: { kind: 'placed', plateType: 'PL', consumables: [], recovery: { state: 'requested', reason: 'allDiscarded', transport: 22 } } },
          { place: 4, counts: [], priority: null, plate: { kind: 'placed', plateType: 'PL', consumables: [], recovery: { state: 'decided', reason: 'deviceInstruction', waitingForProcessing: true } } },
          { place: 5, counts: [], priority: null, plate: { kind: 'none' } },
        ],
      }),
    );

    const [plates] = inside.stockers;
    expect(plates).toEqual({
      name: 'ストッカー（プレートの置き場所 5枚）',
      layout: 'plate',
      places: [
        {
          number: 1,
          plateType: 'PL',
          items: [
            { id: 'C-1', variety: 'DR-5', note: '新品', tone: 'normal' },
            { id: 'C-2', variety: 'DR-5', note: '中古品・廃棄', tone: 'collect' },
          ],
          state: 'プレートがある（まだ使う）',
          tone: 'ok',
        },
        { number: 2, plateType: null, items: [], state: 'ステーション ST0002 に頼んでいる（作れると応答）', tone: 'quiet' },
        { number: 3, plateType: 'PL', items: [], state: 'すべて廃棄。回収する途中（搬送 #22）', tone: 'attention' },
        { number: 4, plateType: 'PL', items: [], state: '装置の指示で回収する。加工部のものが戻るのを待っている', tone: 'attention' },
        { number: 5, plateType: null, items: [], state: '空き', tone: 'quiet' },
      ],
    });
  });

  it('確かめてくださいの置き場所は、目立たせて様子の文で知らせ、置いてあるプレートがあればそれも出す', () => {
    const inside = deviceInsideOf(
      device({
        platePlaces: [
          { place: 1, counts: [{ variety: 'DB-1', count: 2 }], priority: null, plate: { kind: 'none' }, needsCheck: true },
          { place: 2, counts: [], priority: null, plate: { kind: 'placed', plateType: 'PL', consumables: [], recovery: { state: 'none' } }, needsCheck: true },
        ],
      }),
    );

    const [plates] = inside.stockers;
    expect(plates?.layout === 'plate' ? plates.places : []).toEqual([
      { number: 1, plateType: null, items: [], state: '確かめてください（届けるプレートが所在不明になりました）', tone: 'attention', needsCheck: true },
      { number: 2, plateType: 'PL', items: [], state: '確かめてください（届けるプレートが所在不明になりました）', tone: 'attention', needsCheck: true },
    ]);
    expect(inside.places.map((p) => [p.state, p.needsCheck])).toEqual([
      ['確かめてください（届けるプレートが所在不明になりました）', true],
      ['確かめてください（届けるプレートが所在不明になりました）', true],
    ]);
  });

  it('スロットとプレートの置き場所の両方がある装置は、スロットのストッカーのあとに置き場所を出す', () => {
    const inside = deviceInsideOf(device({ stockerSlots: [{ stocker: 1, slot: 1, consumable: null }], platePlaces: [{ place: 1, counts: [], priority: null, plate: { kind: 'none' } }] }));

    expect(inside.stockers.map((s) => s.name)).toEqual(['ストッカー1', 'ストッカー（プレートの置き場所 1枚）']);
  });

  it('品種ごとの状態は、設定の個数とある新品から決める', () => {
    const inside = deviceInsideOf(
      device({
        stocker: [
          { variety: 'A', target: 2, have: 2, priority: null },
          { variety: 'B', target: 2, have: 1, priority: null },
          { variety: 'C', target: 1, have: 2, priority: null },
          { variety: 'D', target: 0, have: 1, priority: null },
        ],
      }),
    );

    expect(inside.setting.map((r) => r.status)).toEqual(['enough', 'short', 'excess', 'notInSetting']);
  });
});

const station = (more: Partial<StationStatus> = {}): StationStatus => ({
  id: 'ST0001',
  panel: 'ST',
  needsCheck: 0,
  replenishWaiting: 0,
  stock: [],
  items: [],
  emptyPlates: [],
  plateRequests: [],
  ...more,
});

describe('stationInventoryOf（ステーションの在庫の画面に出す、ステーション）', () => {
  const at = new Date('2026-11-25T09:30:00Z');

  it('空のプレートの枚数と、頼んでいるプレートを、届け先・中身・様子の文にして出す', () => {
    const inventory = stationInventoryOf(
      station({
        emptyPlates: [{ plateType: 'PL', count: 3 }],
        plateRequests: [
          { request: 3, device: 'BB0001', place: 1, contents: [{ variety: 'DB-1', count: 2 }, { variety: 'DB-2', count: 1 }], stage: 'accepted', requestedAt: at, unanswered: false },
          { request: 4, device: 'BB0001', place: 2, contents: [{ variety: 'DB-1', count: 1 }], stage: 'requested', requestedAt: at, unanswered: true },
          { request: 5, device: 'CC0001', place: 1, contents: [{ variety: 'DB-1', count: 1 }], stage: 'made', requestedAt: at, unanswered: false },
        ],
      }),
    );

    expect(inventory.emptyPlates).toEqual([{ plateType: 'PL', count: 3 }]);
    expect(inventory.plateRequests).toEqual([
      { request: 3, requestedAt: at, to: 'BB0001 の置き場所1', contents: 'DB-1 2個、DB-2 1個', state: '作れると応答', tone: 'ok', note: null },
      { request: 4, requestedAt: at, to: 'BB0001 の置き場所2', contents: 'DB-1 1個', state: '応答がない', tone: 'attention', note: '頼んでから決まった時間たっても、応答もできた知らせもありません。ステーションを確かめてください。' },
      { request: 5, requestedAt: at, to: 'CC0001 の置き場所1', contents: 'DB-1 1個', state: 'できた。届ける途中', tone: 'ok', note: null },
    ]);
  });

  it('品種ごとの数と、消耗品ごとの状態を出す', () => {
    const inventory = stationInventoryOf(
      station({
        stock: [{ variety: 'DR-5', available: 1, reserved: 1, replenishWaiting: 2 }],
        items: [
          { id: 'T-1', variety: 'DR-5', condition: 'new', arrivedAt: at, state: { kind: 'deliverable' } },
          { id: 'T-2', variety: 'DR-5', condition: 'new', arrivedAt: at, state: { kind: 'reserved', device: 'AA0001' } },
          { id: 'T-3', variety: 'DR-5', condition: 'new', arrivedAt: at, state: { kind: 'designated', device: 'BB0001' } },
          { id: 'T-4', variety: 'DR-5', condition: 'new', arrivedAt: at, state: { kind: 'shipping' } },
          { id: 'U-1', variety: 'DR-5', condition: 'used', arrivedAt: at, state: { kind: 'notDeliverable' } },
        ],
      }),
    );

    expect(inventory).toMatchObject({ id: 'ST0001', panel: 'ST', summary: [{ variety: 'DR-5', available: 1, reserved: 1, replenishWaiting: 2 }] });
    expect(inventory.items).toEqual([
      { id: 'T-1', variety: 'DR-5', condition: 'new', receivedAt: at, state: { kind: 'available' } },
      { id: 'T-2', variety: 'DR-5', condition: 'new', receivedAt: at, state: { kind: 'reserved', device: 'AA0001' } },
      { id: 'T-3', variety: 'DR-5', condition: 'new', receivedAt: at, state: { kind: 'nominated', device: 'BB0001' } },
      { id: 'T-4', variety: 'DR-5', condition: 'new', receivedAt: at, state: { kind: 'shipping' } },
      { id: 'U-1', variety: 'DR-5', condition: 'used', receivedAt: at, state: { kind: 'notDeliverable' } },
    ]);
  });

  it.each([
    ['unregisteredId', '登録されていない ID として入ってきました。'],
    ['foundAfterLost', '所在不明だったものが、ステーションで見つかりました。'],
    ['idMismatch', '装置で ID が食い違ったので、回収しました。'],
  ] as const)('要確認には、要確認になったわけを付ける（%s）', (reason, text) => {
    const inventory = stationInventoryOf(station({ items: [{ id: 'X-1', variety: null, condition: null, arrivedAt: at, state: { kind: 'needsCheck', reason, shipmentRequested: false } }] }));

    expect(inventory.items[0]).toEqual({ id: 'X-1', variety: null, condition: null, receivedAt: at, state: { kind: 'needsCheck', reason: text } });
  });
});
