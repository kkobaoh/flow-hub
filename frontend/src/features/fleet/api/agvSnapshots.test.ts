import { describe, expect, it } from 'vitest';
import { sampleLayout } from '../../../app/demo/sampleLayout';
import { mapOverlays, parseAgvs, toAgvDetails, type AgvWire } from './agvSnapshots';

const wire = (overrides: Partial<AgvWire> = {}): AgvWire => ({
  id: 'AG0001',
  panel: 'P3',
  heading: 90,
  state: 'idle',
  control: 'auto',
  carrierMoving: false,
  batteryPercent: 72,
  reservedPanels: ['P3'],
  route: [],
  transport: null,
  manual: 'none',
  waiting: { kind: 'none', agv: null, panel: null },
  charging: 'unknown',
  ...overrides,
});

/** サーバーから届く形（JSON）。AGV のシリアルナンバーの項目名が、型にした形と違う。 */
const json = ({ id, waiting, ...rest }: AgvWire): Record<string, unknown> => {
  if (waiting === undefined) {
    return { serialNumber: id, ...rest };
  }
  const { agv, ...waitingRest } = waiting;
  return { serialNumber: id, ...rest, waiting: { ...waitingRest, agvSerialNumber: agv } };
};

describe('parseAgvs', () => {
  it('サーバーから届いた AGV の様子を、型にする', () => {
    const value = { version: 4, agvs: [wire(), wire({ id: 'AG0002', panel: null, heading: null, state: 'unregistered', batteryPercent: null })] };

    expect(parseAgvs({ version: 4, agvs: value.agvs.map(json) })).toEqual(value);
  });

  it.each([
    ['並びがない', { version: 1 }],
    ['番号が正しくない', { version: 0, agvs: [] }],
    ['ID が空', { version: 1, agvs: [json(wire({ id: '' }))] }],
    ['知らない状態', { version: 1, agvs: [json(wire({ state: 'sleeping' as never }))] }],
    ['知らないコントロールステータス', { version: 1, agvs: [json(wire({ control: 'remote' as never }))] }],
    ['向きが範囲の外', { version: 1, agvs: [json(wire({ heading: 360 }))] }],
    ['パネルと向きの片方だけ', { version: 1, agvs: [json(wire({ heading: null }))] }],
    ['充電残量が範囲の外', { version: 1, agvs: [json(wire({ batteryPercent: 101 }))] }],
    ['予約が並びでない', { version: 1, agvs: [json(wire({ reservedPanels: 'P3' as never }))] }],
    ['経路に空のパネル', { version: 1, agvs: [json(wire({ route: ['P3', ''] }))] }],
    ['知らないマニュアルの様子', { version: 1, agvs: [json(wire({ manual: 'running' as never }))] }],
    ['知らない待ち方', { version: 1, agvs: [json(wire({ waiting: { kind: 'sleeping' } as never }))] }],
    ['知らない充電の様子', { version: 1, agvs: [json(wire({ charging: 'maybe' as never }))] }],
    ['順番待ちに相手がない', { version: 1, agvs: [json(wire({ waiting: { kind: 'turn', agv: null, panel: 'P5' } as never }))] }],
    ['知らない搬送の段階', { version: 1, agvs: [json(wire({ transport: { id: 1, from: 'ST0001', to: 'AA0001', stage: 'flying' as never, paused: false } }))] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseAgvs(value)).toThrow();
  });
});

describe('toAgvDetails', () => {
  it('マップにあるパネルにいれば、マップの上に置く。印の名前は ID そのまま', () => {
    const [agv] = toAgvDetails([wire()], sampleLayout);

    expect(agv).toMatchObject({ id: 'AG0001', label: 'AG0001', position: { kind: 'onMap', panel: 'P3', heading: 90 }, control: 'auto', batteryPercent: 72 });
  });

  it.each([
    ['charging', 'charging'],
    ['failed', 'notCharging'],
    ['unknown', 'unknown'],
  ] as const)('充電しているかを、標示灯の決め方に渡す（%s）', (charging, expected) => {
    const [agv] = toAgvDetails([wire({ charging })], sampleLayout);

    expect(agv?.status.charging).toBe(expected);
  });

  it('充電しているかが届いていなければ、わからないとする', () => {
    const { charging: _, ...old } = json(wire());

    expect(parseAgvs({ version: 1, agvs: [old] }).agvs[0]?.charging).toBe('unknown');
  });

  it('通信が切れているおそれをカードに渡す。届いていなければ、おそれはないとする', () => {
    const [lost] = toAgvDetails(parseAgvs({ version: 1, agvs: [{ ...json(wire()), contactMaybeLost: true }] }).agvs, sampleLayout);
    const [old] = toAgvDetails(parseAgvs({ version: 1, agvs: [json(wire())] }).agvs, sampleLayout);

    expect(lost?.contactMaybeLost).toBe(true);
    expect(old?.contactMaybeLost).toBe(false);
    expect(() => parseAgvs({ version: 1, agvs: [{ ...json(wire()), contactMaybeLost: 'yes' }] })).toThrow();
  });

  it('待っているわけが届いていなければ、待っていないとする', () => {
    const { waiting: _, ...old } = json(wire());

    expect(parseAgvs({ version: 1, agvs: [old] }).agvs[0]?.waiting).toEqual({ kind: 'none', agv: null, panel: null });
  });

  it('待っているわけを、カードに出す言葉にする', () => {
    const agvs = toAgvDetails(
      [
        wire({ waiting: { kind: 'turn', agv: 'AG0002', panel: 'P5' } }),
        wire({ id: 'AG0002', waiting: { kind: 'blocked', agv: null, panel: null } }),
        wire({ id: 'AG0003' }),
      ],
      sampleLayout,
    );

    expect(agvs.map((a) => a.waiting)).toEqual(['順番待ち（AG0002 が P5 を通るのを待っています）', '塞がれて行けません', null]);
  });

  it('マニュアルで今走らせているものを、マニュアルの欄に渡す', () => {
    const agvs = toAgvDetails([wire({ manual: 'destination' }), wire({ id: 'AG0002', manual: 'steps' }), wire({ id: 'AG0003' })], sampleLayout);

    expect(agvs.map((a) => a.manualActivity)).toEqual(['destination', 'steps', 'none']);
  });

  it('位置が届いていなければ、位置がわからない', () => {
    const [agv] = toAgvDetails([wire({ panel: null, heading: null, state: 'unregistered' })], sampleLayout);

    expect(agv?.position).toEqual({ kind: 'unknown' });
    expect(agv?.operation).toBe('positionUnknown');
  });

  it('描いているマップにないパネルにいれば、マップの外にいるとして、届いたパネルを持つ', () => {
    const [agv] = toAgvDetails([wire({ panel: 'P99', heading: 180 })], sampleLayout);

    expect(agv?.position).toEqual({ kind: 'offMap', panel: 'P99', heading: 180 });
  });

  it.each([
    ['idle', 'idle', 'idle'],
    ['moving', 'moving', 'traveling'],
    ['emergencyStopped', 'idle', 'emergencyStopped'],
    ['error', 'idle', 'fault'],
    ['resettingPosition', 'idle', 'awaitingPositionReset'],
    ['unregistered', 'idle', 'positionUnknown'],
  ] as const)('状態 %s を、動き %s・画面の状態 %s にする', (state, activity, operation) => {
    const [agv] = toAgvDetails([wire({ state })], sampleLayout);

    expect(agv?.status.activity).toBe(activity);
    expect(agv?.operation).toBe(operation);
  });

  it('充電しているかは、AGV から知らせがないので、わからないにする。キャリアの上げ下げは届いたとおり', () => {
    const [agv] = toAgvDetails([wire({ carrierMoving: true })], sampleLayout);

    expect(agv?.status).toEqual({ activity: 'idle', charging: 'unknown', carrierMoving: true });
  });

  it('割り当て済みの搬送がなければ、なし', () => {
    expect(toAgvDetails([wire()], sampleLayout)[0]?.transport).toBeNull();
  });

  it('割り当て済みの搬送は、番号と搬送元から搬送先、今の段階にする', () => {
    const transport = { id: 12, from: 'ST0001', to: 'AA0001', stage: 'movingToDestination', paused: false } as const;

    expect(toAgvDetails([wire({ transport })], sampleLayout)[0]?.transport).toEqual({ label: '#12 ST0001 から AA0001 へ', step: '搬送先へ移動' });
    expect(toAgvDetails([wire({ transport: { ...transport, work: 'W-1' } })], sampleLayout)[0]?.transport?.label).toBe('#12 ワーク W-1 を ST0001 から AA0001 へ');
  });

  it('搬送の閲覧の権限がなくて隠した搬送は、なしと区別して、隠した印を付ける', () => {
    const parsed = parseAgvs({ version: 1, agvs: [{ ...json(wire()), transportHidden: true }, { ...json(wire({ id: 'AG0002' })), transportHidden: false }] });

    expect(parsed.agvs.map((a) => a.transportHidden)).toEqual([true, undefined]);
    const [hidden, none] = toAgvDetails(parsed.agvs, sampleLayout);
    expect(hidden).toMatchObject({ transport: null, transportHidden: true });
    expect(none?.transportHidden).toBeUndefined();
  });

  it.each([
    ['搬送と隠した印の両方', { transport: { id: 1, from: 'ST0001', to: 'AA0001', stage: 'movingToSource', paused: false }, transportHidden: true }],
    ['隠した印が真偽でない', { transportHidden: 'yes' }],
  ])('隠した印の形が正しくなければ、例外にする（%s）', (_, extra) => {
    expect(() => parseAgvs({ version: 1, agvs: [{ ...json(wire()), ...extra }] })).toThrow();
  });

  it('一時停止している搬送は、段階に一時停止中と添える', () => {
    const transport = { id: 3, from: 'AA0001', to: 'ST0001', stage: 'transferringAtSource', paused: true } as const;

    expect(toAgvDetails([wire({ transport })], sampleLayout)[0]?.transport?.step).toBe('搬送元で受け渡し中（一時停止中）');
  });
});

describe('mapOverlays（予約しているパネルと走る予定の経路）', () => {
  it('すべての AGV の予約しているパネルを、重ねずに集める（いるパネルも含む）', () => {
    const overlays = mapOverlays([wire({ reservedPanels: ['P3', 'P4'] }), wire({ id: 'AG0002', reservedPanels: ['SB', 'P4'] })], sampleLayout);

    expect([...overlays.reservedPanels].sort()).toEqual(['P3', 'P4', 'SB']);
  });

  it('走る予定の経路は、AGV ごとに1本にする（走る予定がなければ描かない）', () => {
    const overlays = mapOverlays([wire({ route: ['P3', 'P4', 'P5'] }), wire({ id: 'AG0002', route: [] })], sampleLayout);

    expect(overlays.routes).toEqual([['P3', 'P4', 'P5']]);
  });

  it('描いているマップにないパネルは、予約から外し、そのパネルを通る経路は描かない', () => {
    const overlays = mapOverlays([wire({ reservedPanels: ['P3', 'P99'], route: ['P3', 'P99'] })], sampleLayout);

    expect(overlays.reservedPanels).toEqual(['P3']);
    expect(overlays.routes).toEqual([]);
  });
});
