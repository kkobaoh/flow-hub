import { afterEach, describe, expect, it, vi } from 'vitest';
import { setLanguage } from '../../../shared/i18n/language';
import { configurationNotice, configurationRequest, parseConfiguration, sendConfigurationCommand } from './configurationSnapshot';

const wire = {
  version: 3,
  processTypes: ['drill'],
  kinds: [
    { id: 'dicingBlade', name: 'ダイシングブレード', carriage: 'plate', processType: 'drill', plate: 'PL', carrier: null, capacity: null, hasVarieties: false },
    { id: 'precutBoard', name: 'プリカットボード', carriage: 'plate', processType: null, plate: null, carrier: null, capacity: null, hasVarieties: false },
    { id: 'grinderWheel', name: 'グラインダーホイール', carriage: 'carrier', processType: 'drill', plate: null, carrier: 'X', capacity: 2, hasVarieties: true },
  ],
  plateTypes: [{ id: 'PL', capacity: 4, usedBy: ['dicingBlade'], emptyPlates: [{ stationSerialNumber: 'ST0002', count: 3 }] }],
  plateCarrier: 'plate-carrier',
  varieties: [{ id: 'DR-5', kind: 'grinderWheel', expected: ['T-5'], stocked: ['T-1'], inUse: true}],
  devices: [{ serialNumber: 'AA0001', panel: 'D1', slots: [2, 3], occupied: [{ stocker: 2, slot: 3 }, { stocker: 2, slot: 1 }], inUse: true, ranks: [{ stocker: 2, slot: 1, rank: 1 }], platePlaces: 2, kind: '' }],
  stations: [{ serialNumber: 'ST0001', panel: 'ST', inUse: false, kinds: ['grinderWheel'] }],
  stationSelection: 'oldest',
  workSizes: ['12インチ', '8インチ'],
  frameTypes: ['標準フレーム'],
  deviceWorkSettings: [{ serialNumber: 'AA0001', input: 'bare', output: 'framed', capacity: 2 }],
  loaders: [
    { serialNumber: 'LD0001', panel: 'L1', kind: 'LD', input: 'bare', output: 'framed', capacity: 3 },
    { serialNumber: 'LD0002', panel: 'L2', kind: '搬入口', input: null, output: null, capacity: null },
  ],
  recipes: [{ id: 'R1', steps: [[{ serialNumber: 'AA0001', deviceData: 'cut-12' }]] }],
  framedWorkCarrier: 'frame-carrier',
  bareWorkCarrier: null,
  workDesignationSource: 'upstream',
  revisions: { process: 'b-1', kind: 'b-2', plate: 'b-3', variety: 'b-4', device: 'b-5', station: 'b-6', deviceWork: 'b-7', loader: 'b-8', recipe: 'b-9', workSize: 'b-10', frameType: 'b-11' },
};

describe('parseConfiguration', () => {
  it('消耗品の種類の名前は、サーバーのコードで決まっているので、英語の画面では英語にする', () => {
    setLanguage('en');
    expect(parseConfiguration(wire).kinds.map((k) => k.name)).toEqual(['Dicing blade', 'Precut board', 'Grinder wheel']);
  });

  it('編集マップ用の設備一覧は、スロットの中身を受け取らずに表示できる', () => {
    const devices = [{ serialNumber: 'AA0001', panel: 'D1', slots: [], occupied: [], inUse: false, platePlaces: 0, kind: '' }];
    expect(parseConfiguration({ ...wire, locationsOnly: true, devices }).devices[0]?.panel).toBe('D1');
  });
  it('サーバーから届いた消耗品の構成を、型にする（入庫の予定と在庫にある ID を、対応させた ID にまとめる）', () => {
    expect(parseConfiguration(wire)).toEqual({
      version: 3,
      processKinds: [{ name: 'drill' }],
      kinds: [
        { id: 'dicingBlade', name: 'ダイシングブレード', carriage: 'plate', setup: { carriage: 'plate', processKind: 'drill', plate: 'PL' }, hasVarieties: false },
        { id: 'precutBoard', name: 'プリカットボード', carriage: 'plate', setup: null, hasVarieties: false },
        { id: 'grinderWheel', name: 'グラインダーホイール', carriage: 'carrier', setup: { carriage: 'carrier', processKind: 'drill', carrier: 'X', capacity: 2 }, hasVarieties: true },
      ],
      plateTypes: [{ id: 'PL', capacity: 4, usedBy: ['dicingBlade'], emptyPlates: [{ station: 'ST0002', count: 3 }] }],
      plateCarrier: 'plate-carrier',
      varieties: [{ name: 'DR-5', kind: 'grinderWheel', ids: ['T-5', 'T-1'], stockedIds: ['T-1'], inUse: true}],
      devices: [{ id: 'AA0001', panel: 'D1', slots: [2, 3], occupied: [[], [3, 1]], busy: true, ranks: [{ stocker: 2, slot: 1, rank: 1 }], platePlaces: 2, kind: '' }],
      stations: [{ id: 'ST0001', panel: 'ST', busy: false, kinds: ['grinderWheel'] }],
      stationSelection: 'oldest',
      workSizes: ['12インチ', '8インチ'],
      frameTypes: ['標準フレーム'],
      deviceWorkSettings: [{ device: 'AA0001', input: 'bare', output: 'framed', capacity: 2 }],
      loaders: [
        { id: 'LD0001', panel: 'L1', kind: 'LD', setting: { input: 'bare', output: 'framed', capacity: 3 } },
        { id: 'LD0002', panel: 'L2', kind: '搬入口', setting: null },
      ],
      recipes: [{ id: 'R1', steps: [[{ device: 'AA0001', data: 'cut-12' }]] }],
      workCarriers: { framed: 'frame-carrier', bare: null },
      workDesignationSource: 'upstream',
      upstreamDesignation: 'selectable',
      revisions: { process: 'b-1', kind: 'b-2', plate: 'b-3', variety: 'b-4', device: 'b-5', station: 'b-6', deviceWork: 'b-7', loader: 'b-8', recipe: 'b-9', workSize: 'b-10', frameType: 'b-11' },
    });
  });

  it('タブごとの版がないか、足りなければ、例外にする（保存に添える版がないと保存できないため）', () => {
    expect(() => parseConfiguration({ ...wire, revisions: undefined })).toThrow(TypeError);
    expect(() => parseConfiguration({ ...wire, revisions: { ...wire.revisions, recipe: undefined } })).toThrow(TypeError);
  });

  it('入庫の指定をするもとに「上位」を選べるかを読む（古い形で項目がなければ、選べる）', () => {
    expect(parseConfiguration({ ...wire, upstreamDesignation: 'noHostLink' }).upstreamDesignation).toBe('noHostLink');
    expect(parseConfiguration({ ...wire, upstreamDesignation: 'selectable' }).upstreamDesignation).toBe('selectable');
    expect(parseConfiguration(wire).upstreamDesignation).toBe('selectable');
    expect(() => parseConfiguration({ ...wire, upstreamDesignation: 'maybe' })).toThrow(TypeError);
  });

  it('上位システムとつないでいないので「上位」にできなかったことを、文にする', () => {
    expect(configurationNotice({ kind: 'setDesignationSource', source: 'upstream' }, 'noHostLink')).toBe(
      '上位システムとつないでいないので、入庫したワークに指定するのを「上位システム」にはできません（何も変えていません）。表示を確かめてください。',
    );
  });

  it('ワークの搬送が上位と連携しているとき（レシピは空、入庫の指定をするもとは heldByHost）を読む', () => {
    const parsed = parseConfiguration({ ...wire, recipes: [], workDesignationSource: 'heldByHost' });

    expect(parsed.recipes).toEqual([]);
    expect(parsed.workDesignationSource).toBe('heldByHost');
    // 装置のワークの設定とローダーは、今までどおり届く
    expect(parsed.deviceWorkSettings).toHaveLength(1);
    expect(parsed.loaders).toHaveLength(2);
  });

  it('消耗品の閲覧の権限がなくて在庫にある ID を隠した品種には、隠した印を付ける', () => {
    const hidden = { ...wire, varieties: [{ ...wire.varieties[0], stocked: [], stockedHidden: true }, { ...wire.varieties[0], id: 'DR-6', stockedHidden: false }] };

    expect(parseConfiguration(hidden).varieties).toEqual([
      { name: 'DR-5', kind: 'grinderWheel', ids: ['T-5'], stockedIds: [], stockedHidden: true, inUse: true },
      { name: 'DR-6', kind: 'grinderWheel', ids: ['T-5', 'T-1'], stockedIds: ['T-1'], inUse: true },
    ]);
    expect(() => parseConfiguration({ ...wire, varieties: [{ ...wire.varieties[0], stockedHidden: true }] })).toThrow(); // 隠したのに中身がある
    expect(() => parseConfiguration({ ...wire, varieties: [{ ...wire.varieties[0], stockedHidden: 'yes' }] })).toThrow();
  });

  it.each([
    ['加工の種類の並びがない', { ...wire, processTypes: undefined }],
    ['加工の種類が文字でない', { ...wire, processTypes: [{ id: 'drill' }] }],
    ['キャリアに入る個数が 0', { ...wire, kinds: [{ ...wire.kinds[2], capacity: 0 }] }],
    ['キャリアの種類が空', { ...wire, kinds: [{ ...wire.kinds[2], carrier: '' }] }],
    ['プレート搬送なのにプレートの種類がない', { ...wire, kinds: [{ ...wire.kinds[0], plate: null }] }],
    ['知らない運び方', { ...wire, kinds: [{ ...wire.kinds[0], carriage: 'truck' }] }],
    ['プレートに載る個数が 0', { ...wire, plateTypes: [{ id: 'PL', capacity: 0, usedBy: [], emptyPlates: [] }] }],
    ['空のプレートの枚数が負', { ...wire, plateTypes: [{ id: 'PL', capacity: 4, usedBy: [], emptyPlates: [{ stationSerialNumber: 'ST0002', count: -1 }] }] }],
    ['品種の消耗品の種類がない', { ...wire, varieties: [{ ...wire.varieties[0], kind: undefined }] }],
    ['使われているかがない', { ...wire, varieties: [{ ...wire.varieties[0], inUse: undefined }] }],
    ['入庫の予定が並びでない', { ...wire, varieties: [{ ...wire.varieties[0], expected: 'T-5' }] }],
    ['番号がない', { ...wire, version: undefined }],
    ['ストッカーがない', { ...wire, devices: [{ ...wire.devices[0], slots: [] }] }],
    ['スロットの順位が 0', { ...wire, devices: [{ ...wire.devices[0], ranks: [{ stocker: 1, slot: 1, rank: 0 }] }] }],
    ['ないスロットの順位', { ...wire, devices: [{ ...wire.devices[0], ranks: [{ stocker: 1, slot: 3, rank: 1 }] }] }],
    ['ないストッカーのスロット', { ...wire, devices: [{ ...wire.devices[0], occupied: [{ stocker: 3, slot: 1 }] }] }],
    ['置き場所の枚数が負', { ...wire, devices: [{ ...wire.devices[0], platePlaces: -1 }] }],
    ['ステーションの使われているかがない', { ...wire, stations: [{ serialNumber: 'ST0001', panel: 'ST', kinds: ['grinderWheel'] }] }],
    ['知らない選び方', { ...wire, stationSelection: 'random' }],
    ['ステーションの扱える種類がない', { ...wire, stations: [{ serialNumber: 'ST0001', panel: 'ST', inUse: false }] }],
    ['ワークのサイズが並びでない', { ...wire, workSizes: '12インチ' }],
    ['フレームの種類が空', { ...wire, frameTypes: [''] }],
    ['装置のワークの形が違う', { ...wire, deviceWorkSettings: [{ serialNumber: 'AA0001', input: 'box', output: 'bare', capacity: 1 }] }],
    ['レシピの工程が空', { ...wire, recipes: [{ id: 'R1', steps: [[]] }] }],
    ['レシピのデバイスデータの名前がない', { ...wire, recipes: [{ id: 'R1', steps: [[{ serialNumber: 'AA0001' }]] }] }],
    ['ローダーの形が違う', { ...wire, loaders: [{ serialNumber: 'LD0001', panel: 'L1', kind: 'LD', input: 'box', output: 'bare', capacity: 1 }] }],
    ['ローダーの種類がない', { ...wire, loaders: [{ serialNumber: 'LD0001', panel: 'L1', input: 'bare', output: 'bare', capacity: 1 }] }],
    ['ローダーの受け渡しパネルがない', { ...wire, loaders: [{ serialNumber: 'LD0001', kind: 'LD', input: 'bare', output: 'bare', capacity: 1 }] }],
    ['ワークを運ぶキャリアの種類がない', { ...wire, bareWorkCarrier: undefined }],
    ['知らない入庫の指定をするもと', { ...wire, workDesignationSource: 'robot' }],
    ['ワークを運ぶキャリアの種類が空', { ...wire, framedWorkCarrier: '' }],
    ['装置のワークの持てる数が 0', { ...wire, deviceWorkSettings: [{ serialNumber: 'AA0001', input: 'bare', output: 'bare', capacity: 0 }] }],
  ])('形が正しくなければ、例外にする（%s）', (_, value) => {
    expect(() => parseConfiguration(value)).toThrow();
  });
});

describe('configurationRequest', () => {
  it('加工の種類を加える・消す（名前だけ）', () => {
    expect(configurationRequest({ kind: 'addProcessKind', name: 'drill' })).toEqual({ path: '/configuration/process-types', body: { id: 'drill' } });
    expect(configurationRequest({ kind: 'deleteProcessKind', name: 'drill' })).toEqual({ path: '/configuration/process-types/drill/delete', body: {} });
  });

  it('消耗品の種類の設定と、プレートの種類を加える・変える・消す', () => {
    expect(configurationRequest({ kind: 'editKind', consumableKind: 'dicingBlade', setup: { carriage: 'plate', processKind: 'cut', plate: 'PL' } })).toEqual({
      path: '/configuration/kinds/dicingBlade/edit',
      body: { processType: 'cut', plate: 'PL' },
    });
    expect(configurationRequest({ kind: 'editKind', consumableKind: 'grinderWheel', setup: { carriage: 'carrier', processKind: 'peel', carrier: 'X', capacity: 2 } })).toEqual({
      path: '/configuration/kinds/grinderWheel/edit',
      body: { processType: 'peel', carrier: 'X', capacity: 2 },
    });
    expect(configurationRequest({ kind: 'addPlateType', id: 'PL', capacity: 5 })).toEqual({ path: '/configuration/plate-types', body: { id: 'PL', capacity: 5 } });
    expect(configurationRequest({ kind: 'editPlateType', id: 'PL', capacity: 4 })).toEqual({ path: '/configuration/plate-types/PL/edit', body: { capacity: 4 } });
    expect(configurationRequest({ kind: 'deletePlateType', id: 'PL' })).toEqual({ path: '/configuration/plate-types/PL/delete', body: {} });
    expect(configurationRequest({ kind: 'setPlateCarrier', carrier: 'P' })).toEqual({ path: '/configuration/plate-carrier', body: { carrier: 'P' } });
    expect(configurationNotice({ kind: 'deleteDevice', id: 'DC0001' }, 'kindConflict')).toContain('レシピでほかの装置と同じ工程に並んでいて');
    expect(configurationRequest({ kind: 'setWorkCarrier', form: 'framed', carrier: 'F' })).toEqual({ path: '/configuration/work-carriers/framed', body: { carrier: 'F' } });
    expect(configurationRequest({ kind: 'setWorkCarrier', form: 'bare', carrier: 'B' })).toEqual({ path: '/configuration/work-carriers/bare', body: { carrier: 'B' } });
    expect(configurationRequest({ kind: 'setDesignationSource', source: 'upstream' })).toEqual({ path: '/configuration/work-designation-source', body: { source: 'upstream' } });
    expect(configurationNotice({ kind: 'editPlateType', id: 'PL', capacity: 1 }, 'exceedsStockerSetting')).toBe(
      'プレートの置き場所の設定の個数の合計が、1枚に載る個数を超えるので、変えられませんでした（何も変えていません）。先に置き場所の設定を減らしてください。',
    );
    expect(configurationNotice({ kind: 'deletePlateType', id: 'PL' }, 'inUse')).toBe('そのプレートの種類を使っている消耗品の種類があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
    expect(configurationNotice({ kind: 'editDevice', device: { id: 'DD0001', panel: 'D4', slots: [], slotRanks: [], platePlaces: 1, kind: '' } }, 'placesOccupied')).toBe(
      '減らすプレートの置き場所に、プレートがあるか、頼んでいるプレートがあるので、減らせませんでした（何も変えていません）。表示を確かめてください。',
    );
  });

  it('品種を加える・変える・消す', () => {
    expect(configurationRequest({ kind: 'addVariety', name: 'DR-5', consumableKind: 'grinderWheel' })).toEqual({ path: '/configuration/varieties', body: { id: 'DR-5', kind: 'grinderWheel' } });
    expect(configurationRequest({ kind: 'editVariety', name: 'DR-5', consumableKind: 'dicingBlade' })).toEqual({ path: '/configuration/varieties/DR-5/edit', body: { kind: 'dicingBlade' } });
    expect(configurationRequest({ kind: 'deleteVariety', name: 'DR 5' })).toEqual({ path: '/configuration/varieties/DR%205/delete', body: {} });
  });

  it('入庫の予定を加える・外す', () => {
    expect(configurationRequest({ kind: 'addId', variety: 'DR-5', id: 'T-5' })).toEqual({ path: '/configuration/varieties/DR-5/expected-arrivals', body: { consumable: 'T-5' } });
    expect(configurationRequest({ kind: 'removeId', id: 'T/5' })).toEqual({ path: '/configuration/expected-arrivals/T%2F5/delete', body: {} });
  });
});

describe('configurationRequest（ワークの設定）', () => {
  it('ワークのサイズとフレームの種類を加える・消す（名前だけ）', () => {
    expect(configurationRequest({ kind: 'addWorkSize', name: '12インチ' })).toEqual({ path: '/configuration/work-sizes', body: { id: '12インチ' } });
    expect(configurationRequest({ kind: 'deleteWorkSize', name: '8 inch' })).toEqual({ path: '/configuration/work-sizes/8%20inch/delete', body: {} });
    expect(configurationRequest({ kind: 'addFrameType', name: 'FR' })).toEqual({ path: '/configuration/frame-types', body: { id: 'FR' } });
    expect(configurationRequest({ kind: 'deleteFrameType', name: 'FR' })).toEqual({ path: '/configuration/frame-types/FR/delete', body: {} });
  });

  it('装置のワークの設定を決める・変える・外す', () => {
    const setting = { device: 'AA0001', input: 'bare', output: 'framed', capacity: 2 } as const;
    expect(configurationRequest({ kind: 'addDeviceWork', setting })).toEqual({
      path: '/configuration/device-work-settings',
      body: { serialNumber: 'AA0001', input: 'bare', output: 'framed', capacity: 2 },
    });
    expect(configurationRequest({ kind: 'editDeviceWork', setting })).toEqual({
      path: '/configuration/device-work-settings/AA0001/edit',
      body: { input: 'bare', output: 'framed', capacity: 2 },
    });
    expect(configurationRequest({ kind: 'deleteDeviceWork', device: 'AA0001' })).toEqual({ path: '/configuration/device-work-settings/AA0001/delete', body: {} });
    expect(configurationNotice({ kind: 'deleteDevice', id: 'AA0001' }, 'inUse')).toBe('その装置は、中に消耗品があるか、かかわる搬送があるか、ワークの設定があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
  });

  it('ローダーを加える・変える・消す', () => {
    const loader = { id: 'LD0001', panel: 'L1', kind: 'LD', input: 'bare', output: 'framed', capacity: 3 } as const;
    expect(configurationRequest({ kind: 'addLoader', loader })).toEqual({
      path: '/configuration/loaders',
      body: { serialNumber: 'LD0001', panel: 'L1', kind: 'LD', input: 'bare', output: 'framed', capacity: 3 },
    });
    expect(configurationRequest({ kind: 'editLoader', loader })).toEqual({
      path: '/configuration/loaders/LD0001/edit',
      body: { panel: 'L1', kind: 'LD', input: 'bare', output: 'framed', capacity: 3 },
    });
    expect(configurationRequest({ kind: 'deleteLoader', id: 'LD0001' })).toEqual({ path: '/configuration/loaders/LD0001/delete', body: {} });
    expect(configurationNotice({ kind: 'addLoader', loader }, 'panelUnavailable')).toBe(
      'その受け渡しパネルは、公開中のマップにないか、ほかの装置かステーションかローダーが使っています（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'addLoader', loader }, 'kindRequired')).toContain('ローダーの種類を入れてください。');
    expect(configurationNotice({ kind: 'editLoader', loader }, 'transferInProgress')).toBe(
      'その相手との搬送がまだ終わっていないので、受け渡しパネルを変えられませんでした（何も変えていません）。搬送が終わってから変えてください。',
    );
  });

  it('レシピを加える・直す・消す', () => {
    const recipe = { id: 'R1', steps: [[{ device: 'FR0001', data: 'a' }], [{ device: 'DC0001', data: 'b' }, { device: 'DC0002', data: 'c' }]] };
    expect(configurationRequest({ kind: 'addRecipe', recipe })).toEqual({
      path: '/configuration/recipes',
      body: {
        id: 'R1',
        steps: [[{ serialNumber: 'FR0001', deviceData: 'a' }], [{ serialNumber: 'DC0001', deviceData: 'b' }, { serialNumber: 'DC0002', deviceData: 'c' }]],
      },
    });
    expect(configurationRequest({ kind: 'editRecipe', recipe })).toEqual({
      path: '/configuration/recipes/R1/edit',
      body: { steps: [[{ serialNumber: 'FR0001', deviceData: 'a' }], [{ serialNumber: 'DC0001', deviceData: 'b' }, { serialNumber: 'DC0002', deviceData: 'c' }]] },
    });
    expect(configurationRequest({ kind: 'deleteRecipe', id: 'R1' })).toEqual({ path: '/configuration/recipes/R1/delete', body: {} });
    expect(configurationNotice({ kind: 'addRecipe', recipe }, 'recipeInvalid')).toBe(
      'レシピに合わないところ（ワークを扱わない装置、種類のずれ、形のつながらない工程）があるので、保存できませんでした（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'deleteDeviceWork', device: 'FR0001' }, 'inUse')).toBe(
      'その装置はレシピで使っているので、ワークの設定を外せないか、レシピの形がつながらなくなる形には変えられませんでした（何も変えていません）。表示を確かめてください。',
    );
  });

  it('ワークが使っているローダーと装置の断りの知らせ', () => {
    const loader = { id: 'LD0001', panel: 'L1', kind: 'LD', input: 'bare', output: 'framed', capacity: 3 } as const;
    const setting = { device: 'FR0001', input: 'bare', output: 'framed', capacity: 1 } as const;
    expect(configurationNotice({ kind: 'deleteLoader', id: 'LD0001' }, 'usedByWorks')).toBe(
      'そのローダーは、ワークがいるか、ワークが戻る予定があるので、消せませんでした（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'editLoader', loader }, 'usedByWorks')).toBe(
      'そのローダーは、ワークがいるか、ワークが戻る予定があるので、入庫する形か出庫する形を変えられませんでした（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'deleteDeviceWork', device: 'FR0001' }, 'usedByWorks')).toBe(
      'その装置は、ワークがいるか、ワークが行く予定があるので、ワークの設定を外せませんでした（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'editDeviceWork', setting }, 'usedByWorks')).toBe(
      'その装置は、ワークがいるか、ワークが行く予定があるので、受け取る形か出す形を変えられませんでした（何も変えていません）。表示を確かめてください。',
    );
  });

  it('同じ名前があるとき、見つからないときの知らせ', () => {
    expect(configurationNotice({ kind: 'addWorkSize', name: '12インチ' }, 'alreadyRegistered')).toBe('その名前のワークのサイズは、もう登録してあります（何も変えていません）。ほかの名前を入れてください。');
    expect(configurationNotice({ kind: 'deleteWorkSize', name: '12インチ' }, 'inUse')).toBe('そのサイズは、ワークが使っているので、消せませんでした（何も変えていません）。表示を確かめてください。');
    expect(configurationNotice({ kind: 'deleteFrameType', name: 'FR' }, 'notFound')).toBe('フレームの種類が見つかりませんでした（何も変えていません）。ほかの画面で変えられたかもしれません。表示を確かめてください。');
  });
});

describe('configurationRequest（装置とステーション）', () => {
  it('装置を加える・変える・消す', () => {
    const slotRanks = [{ stocker: 2, slot: 3, rank: 1 }];
    const device = { id: 'BB0001', panel: 'D2', slots: [2, 3], slotRanks, platePlaces: 2, kind: '' };
    expect(configurationRequest({ kind: 'addDevice', device })).toEqual({ path: '/configuration/devices', body: { serialNumber: 'BB0001', panel: 'D2', slots: [2, 3], slotRanks, platePlaces: 2, kind: '' } });
    expect(configurationRequest({ kind: 'editDevice', device })).toEqual({ path: '/configuration/devices/BB0001/edit', body: { panel: 'D2', slots: [2, 3], slotRanks, platePlaces: 2, kind: '' } });
    expect(configurationRequest({ kind: 'deleteDevice', id: 'BB0001' })).toEqual({ path: '/configuration/devices/BB0001/delete', body: {} });
  });

  it('ステーションを加える・変える・消す', () => {
    const station = { id: 'ST0001', panel: 'ST', kinds: ['dicingBlade', 'precutBoard'] };
    expect(configurationRequest({ kind: 'addStation', station })).toEqual({ path: '/configuration/stations', body: { serialNumber: 'ST0001', panel: 'ST', kinds: ['dicingBlade', 'precutBoard'] } });
    expect(configurationRequest({ kind: 'editStation', station })).toEqual({ path: '/configuration/stations/ST0001/edit', body: { panel: 'ST', kinds: ['dicingBlade', 'precutBoard'] } });
    expect(configurationRequest({ kind: 'deleteStation', id: 'ST0001' })).toEqual({ path: '/configuration/stations/ST0001/delete', body: {} });
    expect(configurationRequest({ kind: 'setStationSelection', rule: 'oldest' })).toEqual({ path: '/configuration/station-selection', body: { rule: 'oldest' } });
  });
});

describe('sendConfigurationCommand', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('サーバーの結果を返し、応答がなければ failed にする', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(Response.json({ result: 'inUse' }))
      .mockResolvedValueOnce(Response.json({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(new Response(null, { status: 403 }))
      .mockRejectedValueOnce(new Error('切れた'));
    vi.stubGlobal('fetch', fetch);
    vi.spyOn(console, 'warn').mockImplementation(() => {});

    expect(await sendConfigurationCommand('', { kind: 'deleteVariety', name: 'DR-5' }, 'b-4', 1000)).toBe('inUse');
    expect(fetch).toHaveBeenLastCalledWith('/configuration/varieties/DR-5/delete', expect.objectContaining({
      headers: expect.objectContaining({ 'X-FlowHub-CSRF': 'csrf', 'X-FlowHub-Revision': 'b-4' }),
    }));
    const command = { kind: 'deleteVariety', name: 'DR-5' } as const;
    expect(configurationNotice(command, await sendConfigurationCommand('', command, 'b-4', 1000))).toBe('消耗品の構成を変更する権限がありません（何も変えていません）。表示を確かめてください。');
    expect(await sendConfigurationCommand('', { kind: 'deleteVariety', name: 'DR-5' }, 'b-4', 1000)).toBe('failed');
  });

  it('読んだあとに、ほかの人が同じタブを保存していたら（stale）、そう知らせる', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(Response.json({ requestToken: 'csrf' })).mockResolvedValueOnce(Response.json({ result: 'stale' })));
    const command = { kind: 'setStationSelection', rule: 'oldest' } as const;
    const result = await sendConfigurationCommand('', command, 'b-6', 1000);
    expect(result).toBe('stale');
    expect(configurationNotice(command, result)).toBe(
      '読んだあとに、ほかの人がこのタブの設定を変えたので、保存しませんでした（何も変えていません）。表示は新しくなっています。確かめてから、もう一度直してください。',
    );
  });
});

describe('configurationNotice', () => {
  it('受け付けたら知らせない。断られたら、何を断られたかを出す', () => {
    expect(configurationNotice({ kind: 'deleteVariety', name: 'DR-5' }, 'saved')).toBeNull();
    expect(configurationNotice({ kind: 'addVariety', name: 'DR-5', consumableKind: 'grinderWheel' }, 'alreadyRegistered')).toBe('その名前の品種は、もう登録してあります（何も変えていません）。ほかの名前を入れてください。');
    expect(configurationNotice({ kind: 'addVariety', name: 'DR-5', consumableKind: 'precutBoard' }, 'notFound')).toBe(
      'その品種か消耗品の種類が見つからないか、消耗品の種類の設定がまだです（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'addId', variety: 'DR-5', id: 'T-1' }, 'alreadyRegistered')).toBe('T-1 は、もうほかの品種に対応させてあるか、消耗品の記録にあります（何も変えていません）。ほかの ID を入れてください。');
    expect(configurationNotice({ kind: 'deleteProcessKind', name: 'drill' }, 'inUse')).toBe('その加工の種類に入れた消耗品の種類があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
    expect(configurationNotice({ kind: 'editVariety', name: 'DR-5', consumableKind: 'dicingBlade' }, 'inUse')).toBe(
      'その品種は、消耗品の記録かストッカーの設定で使っているので、消耗品の種類を変えられませんでした（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'removeId', id: 'T-1' }, 'notFound')).toBe('入庫の予定が見つかりませんでした（何も変えていません）。ほかの画面で変えられたかもしれません。表示を確かめてください。');
    // ワークの搬送が上位と連携しているときに、上位の役割の設定（レシピ、入庫の指定をするもと）を頼んで断られた
    expect(configurationNotice({ kind: 'deleteRecipe', id: 'R1' }, 'hostRole')).toBe(
      'この現場では、ワークのレシピと、入庫したワークへの指定は、上位システムが受け持ちます。画面からは変えられません（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'removeId', id: 'T-1' }, 'failed')).toBe('サーバーから応答がなく、保存できたかわかりません。表示を確かめてください。');
    expect(configurationNotice({ kind: 'editStation', station: { id: 'ST0001', panel: 'D2', kinds: ['grinderWheel'] } }, 'inUse')).toBe(
      'そのステーションは、中に消耗品があるか、かかわる搬送があるので、受け渡しパネルか扱える消耗品の種類を変えられませんでした（何も変えていません）。表示を確かめてください。',
    );
    expect(configurationNotice({ kind: 'editDevice', device: { id: 'AA0001', panel: 'D1', slots: [1], slotRanks: [], platePlaces: 0, kind: '' } }, 'exceedsStockerSetting')).toBe(
      'ストッカーの設定の個数の合計より、スロットが少なくなるので、減らせませんでした（何も変えていません）。先にストッカーの設定を減らしてください。',
    );
  });
});
