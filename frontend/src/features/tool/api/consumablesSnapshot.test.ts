import { describe, expect, it } from 'vitest';
import { parseConsumables, toHit, toRecord, type ConsumableData } from './consumablesSnapshot';

const wire = {
  id: 'T-1',
  variety: 'DR-5',
  processType: 'drill',
  condition: 'new',
  location: { kind: 'station', stationSerialNumber: 'ST0001', deviceSerialNumber: null, stocker: null, slot: null, agv: null },
  checkReason: null,
  reservation: { kind: 'delivery', deviceSerialNumber: 'AA0001', transport: 3, assigned: false, from: 'ST0001', to: 'AA0001' },
  designation: { deviceSerialNumber: 'AA0001', assigned: false },
  shipping: false,
};

describe('parseConsumables', () => {
  it('サーバーから届いた消耗品の記録を、型にする', () => {
    expect(parseConsumables({ version: 2, consumables: [wire] })).toEqual({
      version: 2,
      consumables: [
        {
          id: 'T-1',
          variety: 'DR-5',
          processType: 'drill',
          condition: 'new',
          location: { kind: 'station', station: 'ST0001' },
          checkReason: null,
          reservation: { kind: 'delivery', device: 'AA0001', transport: 3, assigned: false },
          designation: { device: 'AA0001', assigned: false },
          shipping: false,
        },
      ],
    });
  });

  it.each([
    ['並びがない', { version: 1 }],
    ['ID がない', { version: 1, consumables: [{ ...wire, id: '' }] }],
    ['知らない所在', { version: 1, consumables: [{ ...wire, location: { kind: 'moon' } }] }],
    ['置き場所の番号がない', { version: 1, consumables: [{ ...wire, location: { kind: 'plate', deviceSerialNumber: 'DD0001' } }] }],
    ['スロットの番号がない', { version: 1, consumables: [{ ...wire, location: { kind: 'slot', deviceSerialNumber: 'AA0001', stocker: 1, slot: null } }] }],
    ['知らない予約', { version: 1, consumables: [{ ...wire, reservation: { ...wire.reservation, kind: 'gift' } }] }],
    ['知らない要確認のわけ', { version: 1, consumables: [{ ...wire, checkReason: 'why' }] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseConsumables(value)).toThrow();
  });
});

const data = (more: Partial<ConsumableData>): ConsumableData => ({
  id: 'T-1',
  variety: 'DR-5',
  processType: 'drill',
  condition: 'new',
  location: { kind: 'station', station: 'ST0001' },
  checkReason: null,
  reservation: null,
  designation: null,
  shipping: false,
  ...more,
});

describe('toRecord（消耗品の検索の画面に出す形にする）', () => {
  it('所在、予約、指名を画面の形にする', () => {
    expect(toRecord(data({ reservation: { kind: 'delivery', device: 'AA0001', transport: 3, assigned: true }, designation: { device: 'AA0001', assigned: true } }))).toEqual({
      id: 'T-1',
      variety: 'DR-5',
      processKind: 'drill',
      condition: 'new',
      location: { kind: 'station', station: 'ST0001' },
      needsCheck: false,
      reservation: { transport: 3, assigned: true, purpose: 'AA0001 へ届ける' },
      nomination: { device: 'AA0001', assigned: true },
      shipping: false,
    });
  });

  it('回収の予約と、要確認と、品種のわからないもの', () => {
    const r = toRecord(data({ variety: null, processType: null, condition: null, checkReason: 'idMismatch', reservation: { kind: 'recovery', device: null, transport: null, assigned: false } }));

    expect(r).toMatchObject({ variety: null, processKind: null, condition: null, needsCheck: true, reservation: { transport: null, assigned: false, purpose: '装置から回収する' } });
  });
});

describe('toHit（マップの「消耗品を探す」に出す形にする）', () => {
  it.each([
    [data({}), { kind: 'equipment', id: 'ST0001' }, 'ST0001', '予約なし'],
    [data({ location: { kind: 'slot', device: 'AA0001', stocker: 1, slot: 2 } }), { kind: 'equipment', id: 'AA0001' }, 'AA0001 のストッカー1 のスロット2', '予約なし'],
    [data({ location: { kind: 'agv', agv: 'AG0001' }, reservation: { kind: 'delivery', device: 'AA0001', transport: 3, assigned: true } }), { kind: 'agv', id: 'AG0001' }, 'AG0001 の中', '届ける予約あり（搬送 #3、AA0001 へ届ける）'],
    [data({ location: { kind: 'unknown' }, checkReason: 'foundAfterLost' }), null, '所在不明', '要確認'],
    [data({ shipping: true }), { kind: 'equipment', id: 'ST0001' }, 'ST0001', '出庫を頼んだ'],
    [data({ designation: { device: 'BB0001', assigned: false } }), { kind: 'equipment', id: 'ST0001' }, 'ST0001', '指名あり（BB0001）'],
  ] as const)('ある場所と、状態の文（%#）', (d, at, where, status) => {
    expect(toHit(d)).toMatchObject({ id: 'T-1', where, status, at });
  });

  it('品種と新品・中古品がわからなければ「不明」', () => {
    expect(toHit(data({ variety: null, condition: null }))).toMatchObject({ variety: '不明', condition: '不明' });
  });
});
