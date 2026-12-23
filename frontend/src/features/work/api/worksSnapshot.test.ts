import { describe, expect, it, vi } from 'vitest';
import { entrySourceText, locationText, parseWorks, progressText, sendWorkCommand, workNotice, workRequest } from './worksSnapshot';

const wire = {
  version: 4,
  works: [
    {
      id: 'TMP-000001',
      temporary: true,
      location: { kind: 'loader', loader: 'LD0001' },
      form: 'bare',
      entrySource: { kind: 'loader', serialNumber: 'LD0001' },
      stage: 'awaiting',
      recipe: null,
      size: null,
      priority: null,
      completedSteps: 0,
      totalSteps: 0,
      enteredAt: '2026-12-08T09:00:00+00:00',
      waitingSince: '2026-12-08T09:00:00+00:00',
    },
    {
      id: 'W-1',
      temporary: false,
      location: { kind: 'device', device: 'FR0001', phase: 'finished' },
      form: 'framed',
      entrySource: { kind: 'loader', serialNumber: 'LD0001' },
      stage: 'designated',
      recipe: 'R1',
      size: '12インチ',
      priority: 2,
      completedSteps: 1,
      totalSteps: 3,
      enteredAt: '2026-12-08T09:00:00+00:00',
      waitingSince: '2026-12-08T09:05:00+00:00',
    },
  ],
  recipes: ['R1'],
  sizes: ['12インチ'],
  loaders: ['LD0001'],
  devices: ['FR0001'],
  designationSource: 'screen',
};

describe('parseWorks', () => {
  it('サーバーから届いたワークの一覧を型にする（指定を待っているワークは designation が null）', () => {
    const parsed = parseWorks(wire);
    expect(parsed.version).toBe(4);
    expect(parsed.recipes).toEqual(['R1']);
    expect(parsed.sizes).toEqual(['12インチ']);
    expect(parsed.devices).toEqual(['FR0001']);
    expect(parsed.loaders).toEqual(['LD0001']);
    expect(parsed.works[0]).toEqual({
      id: 'TMP-000001',
      temporary: true,
      location: { kind: 'loader', loader: 'LD0001' },
      form: 'bare',
      entrySource: { kind: 'loader', serialNumber: 'LD0001' },
      designation: null,
      enteredAt: new Date('2026-12-08T09:00:00Z'),
      waitingSince: new Date('2026-12-08T09:00:00Z'),
    });
    expect(parsed.works[1]?.location).toEqual({ kind: 'device', device: 'FR0001', phase: 'finished' });
    expect(parseWorks({ ...wire, works: [{ ...wire.works[0], location: { kind: 'agv', transport: 7 } }] }).works[0]?.location).toEqual({ kind: 'agv', transport: 7 });
    expect(parseWorks({ ...wire, works: [{ ...wire.works[0], location: { kind: 'unknown', reason: 'idMismatch' } }] }).works[0]?.location).toEqual({ kind: 'unknown', reason: 'idMismatch' });
    expect(parsed.works[1]?.designation).toEqual({ recipe: 'R1', size: '12インチ', priority: 2, completedSteps: 1, totalSteps: 3 });
  });

  describe('ワークの搬送が上位と連携しているとき（サーバーは、ワークの中身を送らない）', () => {
    /** サーバーが送る形：段階は heldByHost、中身は null と 0、装置の上は notTracked（要確認は、そのまま）。 */
    const hostWork = { ...wire.works[0], id: 'W-9', temporary: false, stage: 'heldByHost', location: { kind: 'device', device: 'FR0001', phase: 'notTracked' } };
    const hostWire = { ...wire, works: [hostWork, { ...hostWork, id: 'W-N', location: { kind: 'device', device: 'FR0001', phase: 'needsCheck' } }], recipes: [], sizes: [], designationSource: 'heldByHost', contentsHeldByHost: true };

    it('中身を上位が持つ印と、装置の上の「場所だけ」と、入庫の指定をするもとの「上位に任せている」を読む', () => {
      const parsed = parseWorks(hostWire);

      expect(parsed.contentsHeldByHost).toBe(true);
      expect(parsed.designationSource).toBe('heldByHost');
      expect(parsed.recipes).toEqual([]);
      expect(parsed.works.map((w) => [w.id, w.designation, w.location])).toEqual([
        ['W-9', null, { kind: 'device', device: 'FR0001', phase: 'notTracked' }],
        ['W-N', null, { kind: 'device', device: 'FR0001', phase: 'needsCheck' }],
      ]);
    });

    it('インテグレーテッドでは、印は false。印の項目がない古いサーバーでも、false とみなす', () => {
      expect(parseWorks({ ...wire, contentsHeldByHost: false }).contentsHeldByHost).toBe(false);
      expect(parseWorks(wire).contentsHeldByHost).toBe(false);
    });

    it.each([
      ['印があるのに、指定を待っているワークがある', { ...hostWire, works: [{ ...hostWork, stage: 'awaiting' }] }],
      ['印がないのに、中身を上位が持つワークがある', { ...hostWire, contentsHeldByHost: false, designationSource: 'screen' }],
      ['印があるのに、入庫の指定をするもとが画面', { ...hostWire, designationSource: 'screen' }],
      ['印がないのに、入庫の指定をするもとが上位に任せている', { ...wire, designationSource: 'heldByHost' }],
      ['印が真偽でない', { ...hostWire, contentsHeldByHost: 'yes' }],
    ])('印と中身が食い違っていれば、例外にする（%s）', (_, value) => {
      expect(() => parseWorks(value)).toThrow();
    });
  });

  describe('画面からの入庫の指定の扱い（screenDesignation）', () => {
    const hostWork = { ...wire.works[0], id: 'W-9', temporary: false, stage: 'heldByHost' };
    const hostWire = { ...wire, works: [hostWork], recipes: [], sizes: [], designationSource: 'heldByHost', contentsHeldByHost: true };

    it('画面で指定する、上位に任せる、上位の代わりに画面で指定できる、を読む', () => {
      expect(parseWorks({ ...wire, screenDesignation: 'onScreen' }).screenDesignation).toBe('onScreen');
      expect(parseWorks({ ...wire, designationSource: 'upstream', screenDesignation: 'byHost' }).screenDesignation).toBe('byHost');
      expect(parseWorks({ ...wire, designationSource: 'upstream', screenDesignation: 'standingIn' }).screenDesignation).toBe('standingIn');
      expect(parseWorks({ ...hostWire, screenDesignation: 'byHost' }).screenDesignation).toBe('byHost');
    });

    it('項目がない（足す前のサーバー）ときは、入庫の指定をするもとから、今までどおりに決める（上位の代わりに指定できる、とはしない）', () => {
      expect(parseWorks(wire).screenDesignation).toBe('onScreen');
      expect(parseWorks({ ...wire, designationSource: 'upstream' }).screenDesignation).toBe('byHost');
      expect(parseWorks(hostWire).screenDesignation).toBe('byHost');
    });

    it.each([
      ['知らない値', { ...wire, screenDesignation: 'anyone' }],
      ['画面で指定する現場なのに、上位に任せる', { ...wire, screenDesignation: 'byHost' }],
      ['画面で指定する現場なのに、上位の代わり', { ...wire, screenDesignation: 'standingIn' }],
      ['上位が指定する現場なのに、画面で指定する', { ...wire, designationSource: 'upstream', screenDesignation: 'onScreen' }],
      ['ワークの中身を上位が持つのに、画面で指定する', { ...hostWire, screenDesignation: 'onScreen' }],
      ['ワークの中身を上位が持つのに、上位の代わり', { ...hostWire, screenDesignation: 'standingIn' }],
    ])('入庫の指定をするもとと食い違っていれば、例外にする（%s）', (_, value) => {
      expect(() => parseWorks(value)).toThrow(TypeError);
    });
  });

  it('入庫のもとは、ローダーか、上位が知らせた装置', () => {
    const found = parseWorks({ ...wire, works: [{ ...wire.works[0], entrySource: { kind: 'device', serialNumber: 'FR0001' } }] }).works[0];
    expect(found?.entrySource).toEqual({ kind: 'device', serialNumber: 'FR0001' });
    expect(entrySourceText({ kind: 'loader', serialNumber: 'LD0001' })).toBe('ローダー LD0001');
    expect(entrySourceText({ kind: 'device', serialNumber: 'FR0001' })).toBe('装置 FR0001（上位の知らせ）');
  });

  it.each([
    ['番号がない', { ...wire, version: undefined }],
    ['ローダーの並びがない', { ...wire, loaders: undefined }],
    ['知らない入庫の指定をするもと', { ...wire, designationSource: 'robot' }],
    ['知らない入庫のもと', { ...wire, works: [{ ...wire.works[0], entrySource: { kind: 'station', serialNumber: 'ST0001' } }] }],
    ['入庫のもとがない', { ...wire, works: [{ ...wire.works[0], entrySource: undefined }] }],
    ['知らない進み具合',{ ...wire, works: [{ ...wire.works[0], stage: 'moving' }] }],
    ['知らない所在', { ...wire, works: [{ ...wire.works[0], location: { kind: 'agv' } }] }],
    ['AGV の中なのに搬送がない', { ...wire, works: [{ ...wire.works[0], location: { kind: 'agv' } }] }],
    ['知らない所在不明のわけ', { ...wire, works: [{ ...wire.works[0], location: { kind: 'unknown', reason: 'lost' } }] }],
    ['装置の上の段階がない', { ...wire, works: [{ ...wire.works[0], location: { kind: 'device', device: 'FR0001' } }] }],
    ['指定が済んだのにレシピがない', { ...wire, works: [{ ...wire.works[1], recipe: null }] }],
    ['時刻が読めない', { ...wire, works: [{ ...wire.works[0], enteredAt: 'きのう' }] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseWorks(value)).toThrow();
  });
});

describe('locationText', () => {
  it('ローダーの上と、装置の上（加工中、加工が終わった）を文にする', () => {
    expect(locationText({ kind: 'loader', loader: 'LD0001' })).toBe('ローダー LD0001');
    expect(locationText({ kind: 'device', device: 'FR0001', phase: 'processing' })).toBe('装置 FR0001（加工中）');
    expect(locationText({ kind: 'device', device: 'FR0001', phase: 'finished' })).toBe('装置 FR0001（加工が終わった）');
    expect(locationText({ kind: 'device', device: 'FR0001', phase: 'needsCheck' })).toBe('装置 FR0001（要確認）');
    // 上位と連携しているときは、加工の段階を知らないので、場所だけ
    expect(locationText({ kind: 'device', device: 'FR0001', phase: 'notTracked' })).toBe('装置 FR0001');
    expect(locationText({ kind: 'agv', transport: 7 })).toBe('AGV の中（搬送 #7）');
    expect(locationText({ kind: 'unknown', reason: 'restartedOnAgv' })).toBe('所在不明（AGV の中のまま再起動した）');
  });
});

describe('progressText', () => {
  it('指定を待っている、次の工程、すべての工程が終わったを文にする', () => {
    const designation = { recipe: 'R1', size: '12インチ', priority: null, totalSteps: 2 };
    expect(progressText(null)).toBe('指定を待っている');
    expect(progressText({ ...designation, completedSteps: 1 })).toBe('工程 2 / 全 2');
    expect(progressText({ ...designation, completedSteps: 2 })).toBe('全 2 工程が終わった');
  });
});

describe('workRequest（所在の手直しと加工のリクエストの出し直し）', () => {
  it('所在の手直しは種類と番号と段階と終わった工程の数を、出し直しは空で送る', () => {
    expect(workRequest({ kind: 'location', work: 'W-1', place: { kind: 'loader', loader: 'LD0001' }, completedSteps: 0 })).toEqual({
      path: '/works/W-1/location',
      body: { kind: 'loader', serialNumber: 'LD0001', completedSteps: 0 },
    });
    expect(workRequest({ kind: 'location', work: 'W-1', place: { kind: 'device', device: 'FR0001', phase: 'processing' }, completedSteps: 1 })).toEqual({
      path: '/works/W-1/location',
      body: { kind: 'device', serialNumber: 'FR0001', phase: 'processing', completedSteps: 1 },
    });
    expect(workRequest({ kind: 'retryProcessing', work: 'W-1' })).toEqual({ path: '/works/W-1/retry-processing', body: {} });
    expect(workNotice('corrected')).toBeNull();
    expect(workNotice('accepted')).toBeNull();
    expect(workNotice('refused')).toContain('要確認のまま');
    expect(workNotice('doesNotFitRecipe')).toContain('レシピと合わない');
  });
});

describe('workRequest（上位と連携しているときの、所在だけの手直し）', () => {
  it('種類とシリアルナンバーだけを送る（加工の段階と、終わった工程の数は添えない。添えるとサーバーが断る）', () => {
    expect(workRequest({ kind: 'place', work: 'W-1', place: { kind: 'loader', serialNumber: 'LD0001' } })).toEqual({
      path: '/works/W-1/location',
      body: { kind: 'loader', serialNumber: 'LD0001' },
    });
    expect(workRequest({ kind: 'place', work: 'W 1', place: { kind: 'device', serialNumber: 'FR0001' } })).toEqual({
      path: '/works/W%201/location',
      body: { kind: 'device', serialNumber: 'FR0001' },
    });
  });

  it('サーバーが「上位に任せている」と断った結果（hostRole）を読み、そのことを知らせる', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'token' })).mockResolvedValueOnce(Response.json({ result: 'hostRole' })));
    try {
      expect(await sendWorkCommand('', { kind: 'priority', work: 'W-1', priority: 1 }, 1000)).toBe('hostRole');
    } finally {
      vi.unstubAllGlobals();
    }
    expect(workNotice('hostRole')).toBe('この現場では、その操作は上位システムが行います。画面からはできません（何も変えていません）。表示を確かめてください。');
  });
});

describe('workRequest', () => {
  it('指定、優先度の変更、仮の ID を直す、取り除いたを送る', () => {
    expect(workRequest({ kind: 'designate', work: 'TMP-1', recipe: 'R1', size: '12インチ', priority: 2 })).toEqual({
      path: '/works/TMP-1/designate',
      body: { recipe: 'R1', size: '12インチ', priority: 2 },
    });
    expect(workRequest({ kind: 'designate', work: 'W 1', recipe: 'R1', size: '12インチ', priority: null })).toEqual({
      path: '/works/W%201/designate',
      body: { recipe: 'R1', size: '12インチ' },
    });
    expect(workRequest({ kind: 'priority', work: 'W-1', priority: null })).toEqual({ path: '/works/W-1/priority', body: {} });
    expect(workRequest({ kind: 'rename', work: 'TMP-1', id: 'W-2' })).toEqual({ path: '/works/TMP-1/rename', body: { id: 'W-2' } });
    expect(workRequest({ kind: 'remove', work: 'W-1' })).toEqual({ path: '/works/W-1/remove', body: {} });
  });

  it('断られたときの知らせ（受け付けたら null）', () => {
    expect(workNotice('designated')).toBeNull();
    expect(workNotice('saved')).toBeNull();
    expect(workNotice('inputFormMismatch')).toBe('レシピの最初の工程の装置が受け取る形が、ワークの形と合わないので、指定できませんでした（何も変えていません）。ほかのレシピを選んでください。');
    expect(workNotice('outputFormMismatch')).toBe('レシピの最後の工程の装置が出す形が、入庫したローダーの出庫する形と合わない（出庫は入庫したローダーへ戻します）ので、指定できませんでした（何も変えていません）。ほかのレシピを選んでください。');
    expect(workNotice('entrySourceNotLoader')).toBe('ローダーから入庫したワークではない（上位が、装置の上にあると知らせた）ので、出庫先が決まらず、指定できませんでした（何も変えていません）。表示を確かめてください。');
    expect(workNotice('notTemporary')).toBe('仮の ID のワークではないので、ID を直せませんでした（何も変えていません）。表示を確かめてください。');
    expect(workNotice('alreadyRegistered')).toBe('その ID のワークが、もうあります（何も変えていません）。ほかの ID を入れてください。');
  });

  it('上位システムが指定する現場で、画面からの指定をサーバーが断ったら（上位とつながり直した直後など）、そのことを出す', () => {
    expect(workNotice('hostRole', 'designate')).toBe('この現場では、入庫したワークへの指定は上位システムが行います。画面からは指定できません（何も変えていません）。表示を確かめてください。');
  });
});

describe('覚えている入庫の前の指定（pendingDesignations）', () => {
  const pending = { work: 'W-9', recipe: 'R1', size: '12インチ', priority: 2, receivedAt: '2026-12-23T00:05:00Z' };
  const read = (pendingDesignations: unknown) => parseWorks({ ...wire, pendingDesignations }).pendingDesignations;

  it('ワークの ID、レシピ、サイズ、優先度、受けた時刻を読む。項目がなければ、ないものとする', () => {
    expect(read([pending, { ...pending, work: 'W-8', priority: null }])).toEqual([
      { ...pending, receivedAt: new Date('2026-12-23T00:05:00Z') },
      { ...pending, work: 'W-8', priority: null, receivedAt: new Date('2026-12-23T00:05:00Z') },
    ]);
    expect(parseWorks(wire).pendingDesignations).toEqual([]);
  });

  it.each([['一覧でない', 'W-9'], ['形が違う', [null]], ['優先度が 0', [{ ...pending, priority: 0 }]], ['時刻がない', [{ ...pending, receivedAt: undefined }]]])('%s なら例外にする', (_, value) => {
    expect(() => read(value)).toThrow(TypeError);
  });
});
