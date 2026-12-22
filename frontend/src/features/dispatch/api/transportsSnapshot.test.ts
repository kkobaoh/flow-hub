import { describe, expect, it } from 'vitest';
import { parseTransports, toTransports, type TransportData } from './transportsSnapshot';

const wire = {
  id: 12,
  source: 'ST0001',
  destination: 'AA0001',
  neededBy: '2026-11-25T10:00:00+00:00',
  purpose: 'delivery',
  method: 'kanban',
  cargo: [
    { variety: 'DR-5', count: 2 },
    { variety: null, count: 1 },
  ],
  stage: 'movingToDestination',
  agvSerialNumber: 'AG0001',
  paused: false,
  notReady: null,
  plate: null,
  hostRequested: false,
};

describe('parseTransports', () => {
  it('サーバーから届いた搬送の一覧を、型にする', () => {
    // 型にした形では、AGV のシリアルナンバーの項目名が agv になる
    const { agvSerialNumber, ...rest } = wire;
    const parsed = { ...rest, agv: agvSerialNumber };
    expect(parseTransports({ version: 3, transports: [wire] })).toEqual({
      version: 3,
      transports: [{ ...parsed, neededBy: new Date('2026-11-25T10:00:00Z') }],
    });
  });

  it.each([
    ['並びがない', { version: 1 }],
    ['番号が 0', { version: 1, transports: [{ ...wire, id: 0 }] }],
    ['知らない目的', { version: 1, transports: [{ ...wire, purpose: 'play' }] }],
    ['知らない方式', { version: 1, transports: [{ ...wire, method: 'push' }] }],
    ['知らない段階', { version: 1, transports: [{ ...wire, stage: 'flying' }] }],
    ['必要時刻が読めない', { version: 1, transports: [{ ...wire, neededBy: 'あした' }] }],
    ['数が 0', { version: 1, transports: [{ ...wire, cargo: [{ variety: 'DR-5', count: 0 }] }] }],
    ['割り当て待ちなのに AGV がある', { version: 1, transports: [{ ...wire, stage: 'waiting' }] }],
    ['割り当てたのに AGV がない', { version: 1, transports: [{ ...wire, agvSerialNumber: null }] }],
    ['知らない、まだ動かせない理由', { version: 1, transports: [{ ...wire, notReady: 'sleeping' }] }],
    ['上位の頼みの搬送かが、真偽でない', { version: 1, transports: [{ ...wire, hostRequested: 'yes' }] }],
    ['プレートの置き場所が 0', { version: 1, transports: [{ ...wire, plate: { plateType: 'PL', deviceSerialNumber: 'AA0001', place: 0 } }] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseTransports(value)).toThrow();
  });
});

const data = (more: Partial<TransportData>): TransportData => ({
  id: 12,
  source: 'ST0001',
  destination: 'AA0001',
  neededBy: new Date('2026-11-25T10:00:00Z'),
  purpose: 'delivery',
  method: 'kanban',
  cargo: [{ variety: 'DR-5', count: 2 }],
  stage: 'waiting',
  agv: null,
  paused: false,
  notReady: null,
  plate: null,
  hostRequested: false,
  ...more,
});

describe('toTransports（搬送の一覧の画面に出す形にする）', () => {
  it.each([
    ['kanban', 'カンバン'],
    ['oneTimeKanban', '1回きり'],
    ['abnormalRecovery', '異常の復旧'],
    [null, null],
  ] as const)('方式の札（%s）', (method, label) => {
    expect(toTransports([data({ method })])[0]?.method).toBe(label);
  });

  it('割り当て待ちは待ち行列、割り当てたものは走っている、中断したものは中断したにする', () => {
    const [queued, running, suspended] = toTransports([
      data({ id: 1 }),
      data({ id: 2, stage: 'movingToSource', agv: 'AG0001' }),
      data({ id: 3, stage: 'interrupted', agv: 'AG0002' }),
    ]);

    expect(queued).toMatchObject({ number: 1, status: { stage: 'queued' }, agv: null, step: '割り当て待ち' });
    expect(running).toMatchObject({ number: 2, status: { stage: 'running' }, agv: 'AG0001', step: '搬送元へ移動' });
    expect(suspended).toMatchObject({ number: 3, status: { stage: 'suspended', retry: 'allowed', notReady: null }, agv: 'AG0002', step: '中断' });
  });

  it('受け渡しの途中で中断したものはやり直せない中断にし、AGV がまだ動かせない理由を持たせる', () => {
    const [t] = toTransports([data({ stage: 'interruptedDuringTransfer', agv: 'AG0002', notReady: 'positionReset' })]);

    expect(t).toMatchObject({ status: { stage: 'suspended', retry: 'duringTransfer', notReady: 'positionReset' }, step: '中断（受け渡しの途中）' });
  });

  it('中断した上位の頼みの搬送は、やり直せない中断（上位に返す）にする。受け渡しの途中で中断していても同じ', () => {
    const [plain, during, running, own] = toTransports([
      data({ id: 1, stage: 'interrupted', agv: 'AG0001', hostRequested: true }),
      data({ id: 2, stage: 'interruptedDuringTransfer', agv: 'AG0002', hostRequested: true, notReady: 'notAuto' }),
      data({ id: 3, stage: 'movingToSource', agv: 'AG0003', hostRequested: true }),
      data({ id: 4, stage: 'interrupted', agv: 'AG0004' }),
    ]);

    expect(plain?.status).toEqual({ stage: 'suspended', retry: 'hostRequested', notReady: null });
    expect(during?.status).toEqual({ stage: 'suspended', retry: 'hostRequested', notReady: 'notAuto' });
    expect(running?.status).toEqual({ stage: 'running' });
    expect(own?.status).toEqual({ stage: 'suspended', retry: 'allowed', notReady: null }); // 上位の頼みでなければ、今までどおり
  });

  it('上位の頼みの搬送か（hostRequested）を読む。項目がない古いサーバーでは、上位の頼みでないとみなす', () => {
    const { hostRequested: _, ...old } = wire;

    expect(parseTransports({ version: 1, transports: [{ ...wire, hostRequested: true }] }).transports[0]?.hostRequested).toBe(true);
    expect(parseTransports({ version: 1, transports: [old] }).transports[0]?.hostRequested).toBe(false);
  });

  it('古いサーバーで、まだ動かせない理由の項目がなければ null とみなす', () => {
    const { notReady: _, ...old } = wire;

    expect(parseTransports({ version: 1, transports: [old] }).transports[0]?.notReady).toBeNull();
  });

  it('種類と運ぶものは、頼んだ側から聞いた目的と品種ごとの数で出す', () => {
    const [t] = toTransports([data({ cargo: [{ variety: 'DR-5', count: 2 }, { variety: null, count: 1 }] })]);

    expect(t).toMatchObject({ kind: '届ける', from: 'ST0001', to: 'AA0001', cargo: 'DR-5 2個、不明な消耗品 1個' });
  });

  it.each([
    ['recovery', '回収する'],
    ['deliveryFromAgv', '届ける（AGV から）'],
    ['returnFromAgv', '返す（AGV から）'],
    ['work', 'ワーク'],
    [null, '－'],
  ] as const)('目的の言葉（%s）', (purpose, kind) => {
    expect(toTransports([data({ purpose })])[0]?.kind).toBe(kind);
  });

  it('ワークの搬送は、運ぶものにワークとレシピと次の工程を出す（項目がなければワークの搬送でない）', () => {
    const parsed = parseTransports({ version: 1, transports: [{ ...wire, purpose: 'work', work: { id: 'W-1', recipe: 'R1', completedSteps: 1, totalSteps: 3 } }] }).transports[0]!;
    const done = { ...parsed, work: { id: 'W-1', recipe: 'R1', completedSteps: 3, totalSteps: 3, contentsHeldByHost: false } };
    const awaiting = { ...parsed, work: { id: 'W-2', recipe: null, completedSteps: 0, totalSteps: 0, contentsHeldByHost: false } };

    expect(toTransports([parsed])[0]).toMatchObject({ kind: 'ワーク', cargo: 'ワーク W-1（レシピ R1、工程 2/3）' });
    expect(toTransports([done])[0]?.cargo).toBe('ワーク W-1（レシピ R1、全 3 工程が終わった）');
    expect(toTransports([awaiting])[0]?.cargo).toBe('ワーク W-2');
    expect(parseTransports({ version: 1, transports: [wire] }).transports[0]?.work).toBeUndefined();
  });

  it('中身を上位が持つワーク（contentsHeldByHost）は、運ぶものに ID だけを出す（レシピや工程を出さない）', () => {
    const work = { id: 'W-1', recipe: null, completedSteps: 0, totalSteps: 0, contentsHeldByHost: true };
    const parsed = parseTransports({ version: 1, transports: [{ ...wire, purpose: 'work', hostRequested: true, work }] }).transports[0]!;

    expect(parsed.work).toEqual(work);
    expect(toTransports([parsed])[0]).toMatchObject({ kind: 'ワーク', cargo: 'ワーク W-1' });
    // 印があれば、中身が付いていても出さない
    expect(toTransports([{ ...parsed, work: { ...work, recipe: 'R1', completedSteps: 1, totalSteps: 3 } }])[0]?.cargo).toBe('ワーク W-1');
  });

  it('消耗品の入れ物の搬送（消耗品のスタンダード）は、運ぶものに入れ物の ID と種類を出す（種類がわからなければ ID だけ）', () => {
    const parsed = parseTransports({ version: 1, transports: [{ ...wire, purpose: 'container', method: null, cargo: [{ variety: null, count: 1 }], hostRequested: true, container: { id: 'P-1', kind: 'BLADE' } }] })
      .transports[0]!;

    expect(parsed.container).toEqual({ id: 'P-1', kind: 'BLADE' });
    expect(toTransports([parsed])[0]).toMatchObject({ kind: '入れ物', cargo: '入れ物 P-1（BLADE）' });
    expect(toTransports([{ ...parsed, container: { id: 'P-1', kind: null } }])[0]?.cargo).toBe('入れ物 P-1');
    expect(parseTransports({ version: 1, transports: [wire] }).transports[0]?.container).toBeUndefined();
    expect(() => parseTransports({ version: 1, transports: [{ ...wire, purpose: 'container', container: { id: '' } }] })).toThrow(TypeError);
  });

  it('ワークの、中身を上位が持つ印がなければ（インテグレーテッド。項目のない古いサーバー）、false とみなす。真偽でなければ例外', () => {
    const work = { id: 'W-1', recipe: 'R1', completedSteps: 1, totalSteps: 3 };
    const read = (w: unknown) => parseTransports({ version: 1, transports: [{ ...wire, purpose: 'work', work: w }] }).transports[0]?.work;

    expect(read(work)?.contentsHeldByHost).toBe(false);
    expect(read({ ...work, contentsHeldByHost: false })?.contentsHeldByHost).toBe(false);
    expect(() => read({ ...work, contentsHeldByHost: 'yes' })).toThrow();
  });

  it('プレートの項目がない古いサーバーでも読み、プレートで運ばないものとみなす', () => {
    const { plate: _, ...old } = wire;

    expect(parseTransports({ version: 1, transports: [old] }).transports[0]?.plate).toBeNull();
  });

  it('プレートごと運ぶものは、プレートの種類と1枚と、載っているものと置き場所を出す', () => {
    const plate = { plateType: 'PL', device: 'BB0001', place: 1 };
    const [delivery, recovery, empty] = toTransports([
      data({ plate, cargo: [{ variety: 'DB-1', count: 2 }] }),
      data({ plate, purpose: 'recovery', cargo: [{ variety: 'DB-1', count: 1 }] }),
      data({ plate, purpose: 'recovery', cargo: [] }),
    ]);

    expect(delivery?.cargo).toBe('PL 1枚（DB-1 2個。置き場所1 へ）');
    expect(recovery?.cargo).toBe('PL 1枚（DB-1 1個。置き場所1 から）');
    expect(empty?.cargo).toBe('PL 1枚（置き場所1 から）');
  });

  it('目的がわからないものは、運ぶものの数だけ出す', () => {
    expect(toTransports([data({ purpose: null, cargo: [{ variety: null, count: 3 }] })])[0]?.cargo).toBe('3個');
  });

  it('一時停止中なら、段階の補足に出す', () => {
    expect(toTransports([data({ stage: 'movingToDestination', agv: 'AG0001', paused: true })])[0]?.stepNote).toBe('一時停止中');
    expect(toTransports([data({ stage: 'waiting', agv: null, panelCrowded: true })])[0]?.stepNote).toBe('受け渡しパネルが混んでいます');
  });
});

describe('許可を断ったわけ（plan.md RP-3）', () => {
  const data = (refusal: unknown) => ({
    version: 1,
    transports: [
      { id: 7, source: 'ST0001', destination: 'AA0001', neededBy: '2026-12-05T09:00:00Z', purpose: null, method: null, cargo: [], stage: 'transferringAtDestination', agvSerialNumber: 'AG0001', paused: false, notReady: null, plate: null, refusal },
    ],
  });

  it('断ったわけを、行に出す文にする。項目がなければ断っていない', () => {
    const [refused] = toTransports(parseTransports(data({ reason: 'notEnoughFreeSlots', consumables: ['T-1', 'T-2'] })).transports);
    const [none] = toTransports(parseTransports(data(undefined)).transports);

    expect(refused?.refusal).toBe('受け渡しの許可を断りました（ストッカーに空いているスロットが足りません：T-1、T-2）');
    expect(none?.refusal).toBeNull();
  });

  it('いま頼み直せなければ、その理由を行に渡す', () => {
    const [stopped] = toTransports(parseTransports(data({ reason: 'notInStocker', consumables: [], retry: 'systemStopped' })).transports);
    const [ready] = toTransports(parseTransports(data({ reason: 'notInStocker', consumables: [], retry: 'ready' })).transports);

    expect(stopped?.refusalBlocked).toBe('停止中は受け渡しの許可を出しません。スタートしてから頼み直してください。');
    expect(ready?.refusalBlocked).toBeNull();
  });

  it('知らないわけは、例外にする', () => {
    expect(() => parseTransports(data({ reason: 'sleeping', consumables: [] }))).toThrow();
  });
});
