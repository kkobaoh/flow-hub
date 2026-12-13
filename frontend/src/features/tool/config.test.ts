import { describe, expect, it } from 'vitest';
import {
  deviceDeleteBlockedReason,
  deviceDraftOf,
  deviceProblem,
  deviceWorkProblem,
  recipeProblems,
  draftSlotRanks,
  withoutStocker,
  idProblem,
  panelChoices,
  processKindDeleteBlockedReason,
  processKindProblem,
  removeIdBlockedReason,
  stationDeleteBlockedReason,
  stationProblem,
  varietyDeleteBlockedReason,
  varietyKindChoices,
  varietyProblem,
  kindName,
  type ConsumableKindConfig,
  type DeviceConfig,
  type DeviceDraft,
  type Variety,
} from './config';

const variety = (name: string, overrides: Partial<Variety> = {}): Variety => ({ name, kind: 'grinderWheel', ids: [], stockedIds: [], inUse: false, ...overrides });

const dev1: DeviceConfig = { id: 'AA0001', panel: 'D1', slots: [3, 3], occupied: [[1], [2, 3]], busy: true, ranks: [{ stocker: 2, slot: 1, rank: 1 }], platePlaces: 0, kind: '' };
const empty: DeviceConfig = { id: 'JJ0001', panel: 'D9', slots: [2], occupied: [[]], busy: false, ranks: [], platePlaces: 0, kind: '' };

const deviceDraft = (overrides: Partial<DeviceDraft> = {}): DeviceDraft => ({ id: 'EE0001', panel: 'D5', kind: '', slots: ['3'], places: '0', ranks: {}, ...overrides });

const kinds: ConsumableKindConfig[] = [
  { id: 'dicingBlade', name: 'ダイシングブレード', carriage: 'plate', setup: { carriage: 'plate', processKind: '[加工A]', plate: '[プレートA]' }, hasVarieties: false },
  { id: 'precutBoard', name: 'プリカットボード', carriage: 'plate', setup: { carriage: 'plate', processKind: '[加工A]', plate: '[プレートA]' }, hasVarieties: false },
  { id: 'grinderWheel', name: 'グラインダーホイール', carriage: 'carrier', setup: null, hasVarieties: false },
];

describe('processKindProblem（加工の種類を加えられない理由）', () => {
  it('名前を入れ、同じ名前は使えない', () => {
    expect(processKindProblem(' ', [])).toBe('加工の種類の名前を入れてください。');
    expect(processKindProblem('[加工A]', ['[加工A]'])).toBe('[加工A] は、もう登録してあります。');
    expect(processKindProblem('[加工B]', ['[加工A]'])).toBeNull();
  });
});

describe('消耗品の種類の選び方と名前', () => {
  it('品種に選べるのは、設定を決めた消耗品の種類だけ', () => {
    expect(varietyKindChoices(kinds)).toEqual([
      ['dicingBlade', 'ダイシングブレード'],
      ['precutBoard', 'プリカットボード'],
    ]);
  });

  it('ID を名前にし、知らない ID はそのまま出す', () => {
    expect(kindName('dicingBlade', kinds)).toBe('ダイシングブレード');
    expect(kindName('drill', kinds)).toBe('drill');
  });
});

describe('消すのを押せない理由', () => {
  it('加工の種類は、入れた消耗品の種類がなければ消せる', () => {
    expect(processKindDeleteBlockedReason('[加工A]', kinds)).toBe('ダイシングブレード、プリカットボード を入れているので、消せません。');
    expect(processKindDeleteBlockedReason('[加工Z]', kinds)).toBeNull();
  });

  it('品種は、消耗品の記録やストッカーの設定に使われていなければ消せる', () => {
    expect(varietyDeleteBlockedReason(variety('[品種A]', { inUse: true }))).toBe('[品種A] は、消耗品の記録かストッカーの設定で使っているので、消せません。');
    expect(varietyDeleteBlockedReason(variety('[品種A]'))).toBeNull();
  });

  it('装置とステーションは、中に消耗品がなく、かかわる搬送もなければ消せる', () => {
    expect(deviceDeleteBlockedReason(dev1, false)).toBe('AA0001 は、中に消耗品があるか、かかわる搬送があるので、消せません。');
    expect(deviceDeleteBlockedReason(empty, false)).toBeNull();
    expect(stationDeleteBlockedReason({ id: 'ST0001', panel: 'ST', busy: true, kinds: ['grinderWheel'] })).not.toBeNull();
  });
});

describe('varietyProblem と ID の対応', () => {
  it('品種は、名前と消耗品の種類を入れ、同じ名前は使えない', () => {
    expect(varietyProblem({ name: '', kind: 'grinderWheel' }, [], null)).toBe('品種の名前を入れてください。');
    expect(varietyProblem({ name: '[品種C]', kind: '' }, [], null)).toBe('消耗品の種類を選んでください。');
    expect(varietyProblem({ name: '[品種A]', kind: 'grinderWheel' }, ['[品種A]'], null)).toBe('[品種A] は、もう登録してあります。');
  });

  it('品種の消耗品の種類は、使われていないときだけ変えられる', () => {
    expect(varietyProblem({ name: '[品種A]', kind: 'dicingBlade' }, ['[品種A]'], variety('[品種A]', { inUse: true }))).toBe(
      '[品種A] は使われているので、消耗品の種類を変えられません。',
    );
    expect(varietyProblem({ name: '[品種A]', kind: 'dicingBlade' }, ['[品種A]'], variety('[品種A]'))).toBeNull();
  });

  it('ID は、どの品種にもまだ対応させていないものだけ加えられる', () => {
    const all = [variety('[品種A]', { ids: ['T-0101'] }), variety('[品種B]', { ids: ['T-0201'] })];
    expect(idProblem(' ', all)).toBe('ID を入れてください。');
    expect(idProblem('T-0201', all)).toBe('T-0201 は、もう [品種B] に対応させてあります。');
    expect(idProblem('T-0102', all)).toBeNull();
  });

  it('在庫にある ID は外せない', () => {
    expect(removeIdBlockedReason(variety('[品種A]', { ids: ['T-0101'], stockedIds: ['T-0101'] }), 'T-0101')).toBe('T-0101 は在庫にあるので、外せません。');
    expect(removeIdBlockedReason(variety('[品種A]', { ids: ['T-0102'] }), 'T-0102')).toBeNull();
  });
});

describe('deviceProblem（装置を保存できない理由）', () => {
  it('装置の種類は、空ならシリアルナンバーの先頭の2文字になる。形が違うシリアルナンバーでは、入れてもらう', () => {
    expect(deviceProblem(deviceDraft({ id: 'DR0001', kind: '' }), [], null)).toBeNull();
    expect(deviceProblem(deviceDraft({ id: '1号機', kind: '' }), [], null)).toContain('装置の種類を入れてください');
    expect(deviceProblem(deviceDraft({ id: 'dr0001', kind: ' ' }), [], null)).toContain('装置の種類を入れてください');
    expect(deviceProblem(deviceDraft({ id: '1号機', kind: '研削' }), [], null)).toBeNull();
  });

  it('ID と受け渡しパネルを入れ、スロットの数は 1 以上の整数', () => {
    expect(deviceProblem(deviceDraft({ id: '' }), [], null)).toBe('装置のシリアルナンバーを入れてください。');
    expect(deviceProblem(deviceDraft({ panel: '' }), [], null)).toBe('受け渡しパネルを選んでください。');
    expect(deviceProblem(deviceDraft({ slots: [] }), [], null)).toBeNull(); // ストッカーも置き場所もない装置（ワークだけの装置）も加えられる
    expect(deviceProblem(deviceDraft({ slots: [], places: '2' }), [], null)).toBeNull();
    expect(deviceProblem(deviceDraft({ places: '-1' }), [], null)).toBe('プレートの置き場所の枚数を、0 以上の整数で入れてください。');
    expect(deviceProblem(deviceDraft({ slots: ['3', '0'] }), [], null)).toBe('ストッカー2 のスロットの数を、1 以上の整数で入れてください。');
    expect(deviceProblem(deviceDraft({ id: 'AA0001' }), ['AA0001'], null)).toBe('AA0001 は、もう登録してあります。');
    expect(deviceProblem(deviceDraft(), ['AA0001'], null)).toBeNull();
  });

  it('減らすのは、減るぶんが空のときだけ', () => {
    const draft = deviceDraftOf(dev1);
    expect(deviceProblem({ ...draft, slots: ['3'] }, ['AA0001'], dev1)).toBe('ストッカー2 に消耗品があるので、減らせません。');
    expect(deviceProblem({ ...draft, slots: ['3', '2'] }, ['AA0001'], dev1)).toBe('ストッカー2 のスロット3 に消耗品があるので、減らせません。');
    expect(deviceProblem({ ...draft, slots: ['1', '3', '4'] }, ['AA0001'], dev1)).toBeNull();
  });

  it('受け渡しパネルは、使われていないときだけ変えられる', () => {
    expect(deviceProblem({ ...deviceDraftOf(dev1), panel: 'D7' }, ['AA0001'], dev1)).toBe('AA0001 は使われているので、受け渡しパネルを変えられません。');
    expect(deviceProblem({ ...deviceDraftOf(empty), panel: 'D7' }, ['JJ0001'], empty)).toBeNull();
  });
});

describe('入れるスロットの優先順位', () => {
  it('直すときの下書きは、いまの順位を持つ', () => {
    expect(deviceDraftOf(dev1).ranks).toEqual({ '2-1': '1' });
  });

  it('順位は、空か 1 以上の整数', () => {
    expect(deviceProblem(deviceDraft({ ranks: { '1-2': '0' } }), [], null)).toBe('ストッカー1 のスロット2 の順位は、1 以上の整数で入れてください（空なら設定しません）。');
    expect(deviceProblem(deviceDraft({ ranks: { '1-2': 'a' } }), [], null)).toBe('ストッカー1 のスロット2 の順位は、1 以上の整数で入れてください（空なら設定しません）。');
    expect(deviceProblem(deviceDraft({ ranks: { '1-2': ' ', '1-3': '2' } }), [], null)).toBeNull();
  });

  it('送る順位は、入れたものだけ。スロットを減らして、なくなったスロットの順位は送らない', () => {
    const draft = deviceDraft({ slots: ['3', '1'], ranks: { '1-3': '2', '1-1': ' ', '2-1': '1', '2-2': '5', '3-1': '4' } });
    expect(deviceProblem(draft, [], null)).toBeNull();
    expect(draftSlotRanks(draft)).toEqual([
      { stocker: 1, slot: 3, rank: 2 },
      { stocker: 2, slot: 1, rank: 1 },
    ]);
  });

  it('ストッカーを外すと、そのストッカーの順位を捨て、あとのストッカーの順位を詰める', () => {
    const draft = deviceDraft({ slots: ['2', '3', '1'], ranks: { '1-1': '1', '2-2': '2', '3-1': '3' } });
    expect(withoutStocker(draft, 1)).toEqual({ ...draft, slots: ['2', '1'], ranks: { '1-1': '1', '2-1': '3' } });
  });
});

describe('panelChoices（選べる受け渡しパネル）', () => {
  it('まだどこにも使われていないもの。直すときは、いまのパネルも', () => {
    expect(panelChoices(['D1', 'D2', 'ST', 'SP'], ['D1', 'ST'], null)).toEqual(['D2', 'SP']);
    expect(panelChoices(['D1', 'D2', 'ST', 'SP'], ['D1', 'ST'], 'D1')).toEqual(['D1', 'D2', 'SP']);
  });
});

describe('stationProblem（ステーションを保存できない理由）', () => {
  it('ID と受け渡しパネルを入れ、使われているときはパネルを変えられない', () => {
    const st1 = { id: 'ST0001', panel: 'ST', busy: true, kinds: ['grinderWheel'] };
    const grinderWheel = ['grinderWheel'];
    expect(stationProblem({ id: '', panel: 'ST', kinds: grinderWheel }, [], null, kinds)).toBe('ステーションのシリアルナンバーを入れてください。');
    expect(stationProblem({ id: 'ST0002', panel: '', kinds: grinderWheel }, [], null, kinds)).toBe('受け渡しパネルを選んでください。');
    expect(stationProblem({ id: 'ST0001', panel: 'D2', kinds: grinderWheel }, ['ST0001'], st1, kinds)).toBe('ST0001 は使われているので、受け渡しパネルを変えられません。');
    expect(stationProblem({ id: 'ST0001', panel: 'D2', kinds: grinderWheel }, ['ST0001'], { ...st1, busy: false }, kinds)).toBeNull();
  });

  it('扱える消耗品の種類は1つ以上で、運び方の違うものは一緒に選べない', () => {
    expect(stationProblem({ id: 'ST0002', panel: 'ST', kinds: [] }, [], null, kinds)).toBe('扱える消耗品の種類を、1つ以上選んでください。');
    expect(stationProblem({ id: 'ST0002', panel: 'ST', kinds: ['dicingBlade', 'grinderWheel'] }, [], null, kinds)).toBe(
      '運び方の違う消耗品の種類（プレートで運ぶダイシングブレード・プリカットボードと、グラインダーホイール）は、一緒に選べません。',
    );
    expect(stationProblem({ id: 'ST0002', panel: 'ST', kinds: ['dicingBlade', 'precutBoard'] }, [], null, kinds)).toBeNull();
  });
});

describe('装置のワークの設定', () => {
  it('形は2つとも選び、持てる数は1以上の整数でないと保存できない', () => {
    expect(deviceWorkProblem({ input: '', output: 'bare', capacity: '1' })).toBe('受け取る形を選んでください。');
    expect(deviceWorkProblem({ input: 'bare', output: '', capacity: '1' })).toBe('出す形を選んでください。');
    expect(deviceWorkProblem({ input: 'bare', output: 'framed', capacity: '0' })).toBe('持てる数を、1 以上の整数で入れてください。');
    expect(deviceWorkProblem({ input: 'bare', output: 'framed', capacity: '1.5' })).toBe('持てる数を、1 以上の整数で入れてください。');
    expect(deviceWorkProblem({ input: 'bare', output: 'framed', capacity: ' 2 ' })).toBeNull();
  });

  it('ワークの設定のある装置は、装置のタブから消せない', () => {
    const device = { id: 'DR0001', panel: 'D1', slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind: 'DR' };
    expect(deviceDeleteBlockedReason(device, true)).toBe('DR0001 は、ワークの設定があるので、消せません。先に、装置のワークのタブで外してください。');
    expect(deviceDeleteBlockedReason(device, false)).toBeNull();
  });
});

describe('レシピ', () => {
  const dev = (id: string, kind: string) => ({ id, panel: id, slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind });
  const devices = [dev('FR0001', 'FR'), dev('DC0001', 'DC'), dev('GR0001', 'GR'), dev('BR0001', 'BR'), dev('NW0001', 'NW')];
  const settings = [
    { device: 'FR0001', input: 'bare', output: 'framed', capacity: 1 },
    { device: 'DC0001', input: 'framed', output: 'framed', capacity: 1 },
    { device: 'GR0001', input: 'framed', output: 'framed', capacity: 1 },
    { device: 'BR0001', input: 'bare', output: 'bare', capacity: 1 },
  ] as const;
  const use = (device: string, data = 'd') => ({ device, data });

  it('名前と工程と装置とデバイスデータの名前がそろっていなければ保存できない', () => {
    expect(recipeProblems({ id: '', steps: [[use('FR0001')]] }, [], true, settings, devices)).toEqual(['レシピの名前を入れてください。']);
    expect(recipeProblems({ id: 'R', steps: [] }, [], true, settings, devices)).toEqual(['工程を1つ以上入れてください。']);
    expect(recipeProblems({ id: 'R', steps: [[]] }, [], true, settings, devices)).toEqual(['工程1：装置を1台以上選んでください。']);
    expect(recipeProblems({ id: 'R', steps: [[use('')]] }, [], true, settings, devices)).toEqual(['工程1：装置を選んでください。']);
    expect(recipeProblems({ id: 'R', steps: [[use('FR0001', ' ')]] }, [], true, settings, devices)).toEqual(['工程1：FR0001 のデバイスデータの名前を入れてください。']);
    expect(recipeProblems({ id: 'R', steps: [[use('DC0001'), use('DC0001')]] }, [], true, settings, devices)).toEqual(['工程1：DC0001 を2回並べています。']);
    expect(recipeProblems({ id: 'R', steps: [[use('BR0001')]] }, ['R'], true, settings, devices)).toEqual(['R は、もう登録してあります。']);
  });

  it('ワークを扱わない装置、種類のずれ、形がつながらない装置の組を、工程ごとに出す', () => {
    expect(recipeProblems({ id: 'R', steps: [[use('NW0001')], [use('DC0001'), use('GR0001')], [use('BR0001')]] }, [], true, settings, devices)).toEqual([
      '工程1：NW0001 は、ワークを扱う装置ではありません（装置のワークのタブで決めてください）。',
      '工程2：装置の種類がそろっていません（DC、GR）。',
      '工程3：DC0001 が出す形（フレームに載っている）と、BR0001 が受け取る形（そのまま）が合いません。',
      '工程3：GR0001 が出す形（フレームに載っている）と、BR0001 が受け取る形（そのまま）が合いません。',
    ]);
    expect(recipeProblems({ id: 'R', steps: [[use('FR0001')], [use('DC0001')]] }, [], true, settings, devices)).toEqual([]);
  });
});
