import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import type { ConsumableKindConfig, DeviceConfig, PlateTypeConfig, ProcessKind, StationConfig, Variety } from '../features/tool/config';
import { ToolSettingsPage, type ToolSettingsPageProps } from './ToolSettingsPage';
import type { ConfigurationCommand } from '../features/tool/api/configurationSnapshot';
import { initialRoles } from '../features/auth/permissions';
import { configurationRevisions } from '../testing/revisions';

const processKinds: ProcessKind[] = [{ name: '[加工A]' }, { name: '[加工B]' }];
const kinds: ConsumableKindConfig[] = [
  { id: 'dicingBlade', name: 'ダイシングブレード', carriage: 'plate', setup: { carriage: 'plate', processKind: '[加工B]', plate: '[プレートA]' }, hasVarieties: false },
  { id: 'precutBoard', name: 'プリカットボード', carriage: 'plate', setup: null, hasVarieties: false },
  { id: 'grinderWheel', name: 'グラインダーホイール', carriage: 'carrier', setup: { carriage: 'carrier', processKind: '[加工A]', carrier: '[キャリアA]', capacity: 3 }, hasVarieties: true },
];
const plateTypes: PlateTypeConfig[] = [
  { id: '[プレートA]', capacity: 5, usedBy: ['dicingBlade'], emptyPlates: [{ station: 'ST0002', count: 3 }] },
  { id: '[プレートB]', capacity: 3, usedBy: [], emptyPlates: [] },
];
const varieties: Variety[] = [{ name: '[品種A]', kind: 'grinderWheel', ids: ['T-0101', 'T-0102'], stockedIds: ['T-0101'], inUse: true }];
const devices: DeviceConfig[] = [{ id: 'AA0001', panel: 'D1', slots: [3, 3], occupied: [[1], [3]], busy: true, ranks: [{ stocker: 2, slot: 1, rank: 1 }, { stocker: 1, slot: 3, rank: 2 }], platePlaces: 2, kind: 'ダイサー' }];
const stations: StationConfig[] = [{ id: 'ST0001', panel: 'ST', busy: true, kinds: ['grinderWheel'] }];

type Handler = (...args: readonly unknown[]) => Promise<string | null>;

/**
 * 画面が送る操作（ConfigurationCommand）を、操作ごとの関数の呼び出しに直す（テストで、操作ごとに呼ばれたものを確かめるため）。
 * ID の対応を外す操作は ID だけを送るので、どの品種の ID だったかは、渡した品種から探す。
 */
function operateWith(h: Readonly<Record<keyof typeof defaultHandlers, Handler>>, varietiesShown: readonly Variety[]) {
  return (command: ConfigurationCommand): Promise<string | null> => {
    switch (command.kind) {
      case 'addProcessKind':
        return h.onAddProcessKind(command.name);
      case 'deleteProcessKind':
        return h.onDeleteProcessKind(command.name);
      case 'editKind':
        return h.onSaveKind(command.consumableKind, command.setup);
      case 'addPlateType':
      case 'editPlateType':
        return h.onSavePlateType((command.kind === 'addPlateType' ? null : command.id), { id: command.id, capacity: command.capacity });
      case 'deletePlateType':
        return h.onDeletePlateType(command.id);
      case 'setPlateCarrier':
        return h.onSetPlateCarrier(command.carrier);
      case 'setWorkCarrier':
        return h.onSetWorkCarrier(command.form, command.carrier);
      case 'setDesignationSource':
        return h.onSetDesignationSource(command.source);
      case 'addVariety':
      case 'editVariety':
        return h.onSaveVariety((command.kind === 'addVariety' ? null : command.name), { name: command.name, kind: command.consumableKind });
      case 'deleteVariety':
        return h.onDeleteVariety(command.name);
      case 'addId':
        return h.onAddId(command.variety, command.id);
      case 'removeId':
        return h.onRemoveId((varietiesShown.find((v) => v.ids.includes(command.id))?.name ?? ''), command.id);
      case 'addDevice':
      case 'editDevice':
        return h.onSaveDevice((command.kind === 'addDevice' ? null : command.device.id), command.device);
      case 'deleteDevice':
        return h.onDeleteDevice(command.id);
      case 'addStation':
      case 'editStation':
        return h.onSaveStation((command.kind === 'addStation' ? null : command.station.id), command.station);
      case 'deleteStation':
        return h.onDeleteStation(command.id);
      case 'setStationSelection':
        return h.onSetStationSelection(command.rule);
      case 'addWorkSize':
        return h.onAddWorkSize(command.name);
      case 'deleteWorkSize':
        return h.onDeleteWorkSize(command.name);
      case 'addFrameType':
        return h.onAddFrameType(command.name);
      case 'deleteFrameType':
        return h.onDeleteFrameType(command.name);
      case 'addDeviceWork':
      case 'editDeviceWork':
        return h.onSaveDeviceWork((command.kind === 'editDeviceWork'), command.setting);
      case 'deleteDeviceWork':
        return h.onDeleteDeviceWork(command.device);
      case 'addLoader':
      case 'editLoader':
        return h.onSaveLoader((command.kind === 'editLoader'), command.loader);
      case 'deleteLoader':
        return h.onDeleteLoader(command.id);
      case 'addRecipe':
      case 'editRecipe':
        return h.onSaveRecipe((command.kind === 'editRecipe'), command.recipe);
      case 'deleteRecipe':
        return h.onDeleteRecipe(command.id);
      default:
        throw new Error(`知らない操作です: ${JSON.stringify(command satisfies never)}`);
    }
  };
}

const defaultHandlers = {
  onAddProcessKind: null,
  onDeleteProcessKind: null,
  onSaveKind: null,
  onSavePlateType: null,
  onDeletePlateType: null,
  onSetPlateCarrier: null,
  onSetWorkCarrier: null,
  onSetDesignationSource: null,
  onSaveVariety: null,
  onDeleteVariety: null,
  onAddId: null,
  onRemoveId: null,
  onSaveDevice: null,
  onDeleteDevice: null,
  onSaveStation: null,
  onDeleteStation: null,
  onSetStationSelection: null,
  onAddWorkSize: null,
  onDeleteWorkSize: null,
  onAddFrameType: null,
  onDeleteFrameType: null,
  onSaveDeviceWork: null,
  onDeleteDeviceWork: null,
  onSaveLoader: null,
  onDeleteLoader: null,
  onSaveRecipe: null,
  onDeleteRecipe: null,
} as const;

type HandlerOverrides = Partial<Record<keyof typeof defaultHandlers, ReturnType<typeof vi.fn>>>;

function setup(overrides: Partial<Omit<ToolSettingsPageProps, 'onOperate'>> & HandlerOverrides = {}) {
  const handlerOverrides = Object.fromEntries(Object.entries(overrides).filter(([key]) => key in defaultHandlers));
  const pageOverrides = Object.fromEntries(Object.entries(overrides).filter(([key]) => !(key in defaultHandlers)));
  const created = {
    onAddProcessKind: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteProcessKind: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveKind: vi.fn(() => Promise.resolve<string | null>(null)),
    onSavePlateType: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeletePlateType: vi.fn(() => Promise.resolve<string | null>(null)),
    onSetPlateCarrier: vi.fn(() => Promise.resolve<string | null>(null)),
    onSetWorkCarrier: vi.fn(() => Promise.resolve<string | null>(null)),
    onSetDesignationSource: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveVariety: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteVariety: vi.fn(() => Promise.resolve<string | null>(null)),
    onAddId: vi.fn(() => Promise.resolve<string | null>(null)),
    onRemoveId: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveDevice: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteDevice: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveStation: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteStation: vi.fn(() => Promise.resolve<string | null>(null)),
    onSetStationSelection: vi.fn(() => Promise.resolve<string | null>(null)),
    onAddWorkSize: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteWorkSize: vi.fn(() => Promise.resolve<string | null>(null)),
    onAddFrameType: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteFrameType: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveDeviceWork: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteDeviceWork: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveLoader: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteLoader: vi.fn(() => Promise.resolve<string | null>(null)),
    onSaveRecipe: vi.fn(() => Promise.resolve<string | null>(null)),
    onDeleteRecipe: vi.fn(() => Promise.resolve<string | null>(null)),
  };
  const handlers = { ...created, ...handlerOverrides } as typeof created;
  /** 画面（描き直すときに、変える項目だけを渡す）。 */
  const page = (more: Partial<ToolSettingsPageProps> = {}) => (
    <ToolSettingsPage
      workHostRole={false}
      processKinds={processKinds}
      kinds={kinds}
      plateTypes={plateTypes}
      plateCarrier={null}
      varieties={varieties}
      devices={devices}
      stations={stations}
      stationSelection="nearest"
      workSizes={['12インチ', '8インチ']}
      frameTypes={['標準フレーム']}
      deviceWorkSettings={[]}
      loaders={[]}
      recipes={[]}
      workCarriers={{ framed: null, bare: null }}
      workDesignationSource="screen"
      upstreamDesignation="selectable"
      transferPanels={['D1', 'D2', 'ST', 'SP']}
      permissions={initialRoles.管理者}
      offline={false}
      revisions={configurationRevisions}
      onOperate={operateWith(handlers, (pageOverrides.varieties as readonly Variety[] | undefined) ?? varieties)}
      {...pageOverrides}
      {...more}
    />
  );
  const view = render(page());
  return { ...view, ...handlers, page };
}

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const tab = (c: HTMLElement, name: string) => [...c.querySelectorAll<HTMLButtonElement>('[role="tab"]')].find((t) => t.textContent === name)!;
const row = (c: HTMLElement, first: string) => [...c.querySelectorAll('tbody tr')].find((r) => r.querySelector('td')?.textContent === first)!;
const dialog = (c: HTMLElement) => c.querySelector('[role="dialog"]')!;
const input = (root: Element, label: string) => root.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)!;
const select = (root: Element, label: string) => root.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`)!;

/** ボタンを押し、送った結果を待つ。 */
async function clickAndWait(button: Element) {
  await act(async () => {
    click(button);
    await Promise.resolve();
  });
}

describe('ToolSettingsPage（ワークのサイズとフレームの種類）', () => {
  it('ワークのサイズは名前だけを入れて加え、同じ名前は保存できず、消すときは確かめる', async () => {
    const { container, onAddWorkSize, onDeleteWorkSize } = setup();
    click(tab(container, 'ワークのサイズ'));
    expect(row(container, '12インチ')).toBeDefined();

    click(byText(container, 'ワークのサイズを加える'));
    const d = dialog(container);
    change(input(d, 'ワークのサイズの名前'), '8インチ');
    expect(d.textContent).toContain('8インチ は、もう登録してあります。');
    change(input(d, 'ワークのサイズの名前'), '6インチ');
    await clickAndWait(byText(d, 'ワークのサイズを保存する'));
    expect(onAddWorkSize).toHaveBeenCalledWith('6インチ');

    click(byText(row(container, '8インチ'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, 'ワークのサイズを消す'));
    expect(onDeleteWorkSize).toHaveBeenCalledWith('8インチ');
  });

  it('フレームの種類を加え消す。追加の権限がなければ加えられない', async () => {
    const { container, onDeleteFrameType } = setup({ permissions: new Set(['frameTypeDelete']) });
    click(tab(container, 'フレームの種類'));
    expect(byText(container, 'フレームの種類を加える').disabled).toBe(true);

    click(byText(row(container, '標準フレーム'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, 'フレームの種類を消す'));
    expect(onDeleteFrameType).toHaveBeenCalledWith('標準フレーム');
  });
});

describe('ToolSettingsPage（ワークの搬送が上位と連携している。スタンダード・コネクテッド）', () => {
  const tabLabels = (c: HTMLElement) => [...c.querySelectorAll('[role="tab"]')].map((t) => t.textContent);

  it('レシピのタブ（レシピと、入庫の指定をするもとの設定）を出さない。ほかのワークの設定のタブは残す', () => {
    const { container } = setup({ workHostRole: true });

    expect(tabLabels(container)).toEqual(['加工の種類', '消耗品の種類', 'プレートの種類', '品種', '装置', 'ステーション', '装置のワーク', 'ローダー', 'ワークのサイズ', 'フレームの種類']);
    expect(container.textContent).toContain('この現場では、ワークのレシピと、入庫したワークへの指定は、上位システムが受け持ちます（レシピのタブは出しません）。');
  });

  it('レシピのタブを開いているあいだに、上位に任せることになったら、最初のタブに戻す', () => {
    const { container, rerender, page } = setup();
    click(tab(container, 'レシピ'));
    expect(container.textContent).toContain('入庫したワークに指定するのは');

    rerender(page({ workHostRole: true }));

    expect(tabLabels(container)).not.toContain('レシピ');
    expect(container.textContent).not.toContain('入庫したワークに指定するのは');
    expect(container.querySelector('[role="tab"][aria-selected="true"]')?.textContent).toBe('加工の種類');
  });

  it('インテグレーテッドのときは、レシピのタブを出し、上位システムの説明は出さない', () => {
    const { container } = setup();

    expect(tabLabels(container)).toContain('レシピ');
    expect(container.textContent).not.toContain('上位システムが受け持ちます');
  });

  it('消耗品のスタンダードのときは、品種のタブを出さず、上位システムが受け持つことを出す（レシピのタブは、ワークのモードで決める）', () => {
    const { container } = setup({ consumableHostRole: true });

    expect(tabLabels(container)).toEqual(['加工の種類', '消耗品の種類', 'プレートの種類', '装置', 'ステーション', '装置のワーク', 'ローダー', 'レシピ', 'ワークのサイズ', 'フレームの種類']);
    expect(container.textContent).toContain('この現場では、消耗品の品種と、どの装置へ何を届けるかは、上位システムが受け持ちます（品種のタブは出しません）。');
  });
});

describe('ToolSettingsPage（スタンダードでは使わない設定）', () => {
  const unused = (c: HTMLElement) => c.querySelector('[data-standard-unused]')?.textContent;

  it.each([
    ['装置のワーク', '持てる数は、スタンダードでは使いません。'],
    ['ローダー', '置ける数は、スタンダードでは使いません。'],
    ['ワークのサイズ', 'ワークのサイズは、スタンダードでは使いません。'],
    ['装置', undefined],
  ])('%s のタブに、使わない設定を添える（ほかのモードでは添えない）', (name, text) => {
    const standard = setup({ workHostRole: true, workStandard: true });
    click(tab(standard.container, name));
    expect(unused(standard.container)).toBe(text);

    const connected = setup({ workHostRole: true });
    click(tab(connected.container, name));
    expect(unused(connected.container)).toBeUndefined();
  });
});

describe('ToolSettingsPage（レシピ）', () => {
  const workDevices: DeviceConfig[] = [
    { id: 'FR0001', panel: 'D1', slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind: 'FR' },
    { id: 'DC0001', panel: 'D2', slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind: 'DC' },
    { id: 'NW0001', panel: 'SP', slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind: 'NW' },
  ];
  const workSettings = [
    { device: 'FR0001', input: 'bare', output: 'framed', capacity: 1 },
    { device: 'DC0001', input: 'framed', output: 'framed', capacity: 1 },
  ] as const;

  it('工程を足して、ワークを扱う装置とデバイスデータの名前を選んで加える。形がつながらなければ、どこが合わないかを出して保存できない', async () => {
    const { container, onSaveRecipe } = setup({ devices: workDevices, deviceWorkSettings: workSettings });
    click(tab(container, 'レシピ'));
    click(byText(container, 'レシピを加える'));
    const d = dialog(container);
    expect([...select(d, '工程1 の装置1').options].map((o) => o.value)).toEqual(['', 'DC0001', 'FR0001']);

    change(input(d, 'レシピの名前'), 'R1');
    change(select(d, '工程1 の装置1'), 'DC0001');
    change(input(d, '工程1 の装置1 のデバイスデータの名前'), 'cut');
    click(byText(d, '工程を足す'));
    change(select(d, '工程2 の装置1'), 'FR0001');
    change(input(d, '工程2 の装置1 のデバイスデータの名前'), 'frame');
    expect(d.textContent).toContain('工程2：DC0001 が出す形（フレームに載っている）と、FR0001 が受け取る形（そのまま）が合いません。');
    expect(byText(d, 'レシピを保存する').disabled).toBe(true);

    change(select(d, '工程1 の装置1'), 'FR0001');
    change(select(d, '工程2 の装置1'), 'DC0001');
    await clickAndWait(byText(d, 'レシピを保存する'));

    expect(onSaveRecipe).toHaveBeenCalledWith(false, { id: 'R1', steps: [[{ device: 'FR0001', data: 'cut' }], [{ device: 'DC0001', data: 'frame' }]] });
  });

  it('レシピを一覧に出し、直して消せる', async () => {
    const recipes = [{ id: 'R1', steps: [[{ device: 'FR0001', data: 'a' }], [{ device: 'DC0001', data: 'b' }]] }];
    const { container, onSaveRecipe, onDeleteRecipe } = setup({ devices: workDevices, deviceWorkSettings: workSettings, recipes });
    click(tab(container, 'レシピ'));
    expect(row(container, 'R1').textContent).toContain('1. FR0001 → 2. DC0001');

    click(byText(row(container, 'R1'), '変える'));
    change(input(dialog(container), '工程2 の装置1 のデバイスデータの名前'), 'b2');
    await clickAndWait(byText(dialog(container), 'レシピを保存する'));
    expect(onSaveRecipe).toHaveBeenCalledWith(true, { id: 'R1', steps: [[{ device: 'FR0001', data: 'a' }], [{ device: 'DC0001', data: 'b2' }]] });

    click(byText(row(container, 'R1'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, 'レシピを消す'));
    expect(onDeleteRecipe).toHaveBeenCalledWith('R1');
  });
});

describe('ToolSettingsPage（ローダー）', () => {
  it('ローダーはシリアルナンバーとパネルと形と置ける数を入れて加え、使っているパネルは選べない', async () => {
    const { container, onSaveLoader } = setup({ loaders: [{ id: 'LD0001', panel: 'D2', kind: '搬入口', setting: { input: 'bare', output: 'framed', capacity: 3 } }] });
    click(tab(container, 'ローダー'));
    expect(row(container, 'LD0001').textContent).toContain('そのまま');
    expect(row(container, 'LD0001').textContent).toContain('搬入口');

    click(byText(container, 'ローダーを加える'));
    const d = dialog(container);
    expect([...select(d, '受け渡しパネル').options].map((o) => o.value)).toEqual(['', 'SP']);
    change(input(d, 'ローダーのシリアルナンバー'), 'LD0001');
    expect(d.textContent).toContain('LD0001 は、もう登録してあります。');
    change(input(d, 'ローダーのシリアルナンバー'), 'LD0002');
    change(select(d, '受け渡しパネル'), 'SP');
    expect(d.textContent).toContain('入庫する形を選んでください。');
    change(select(d, '入庫する形'), 'framed');
    change(select(d, '出庫する形'), 'framed');
    expect(input(d, '置ける数').value).toBe('1');
    await clickAndWait(byText(d, 'ローダーを保存する'));

    expect(onSaveLoader).toHaveBeenCalledWith(false, { id: 'LD0002', panel: 'SP', kind: '', input: 'framed', output: 'framed', capacity: 1 });
  });

  it('設定がないローダーは「設定がない」と出し、変えるで設定し、消せる', async () => {
    const { container, onSaveLoader, onDeleteLoader } = setup({ loaders: [{ id: 'LD0009', panel: 'SP', kind: 'LD', setting: null }] });
    click(tab(container, 'ローダー'));
    expect(row(container, 'LD0009').textContent).toContain('設定がない');

    click(byText(row(container, 'LD0009'), '変える'));
    const d = dialog(container);
    change(input(d, 'ローダーの種類（空なら、今のまま）'), ' 搬入口 ');
    change(select(d, '入庫する形'), 'bare');
    change(select(d, '出庫する形'), 'bare');
    await clickAndWait(byText(d, 'ローダーを保存する'));
    expect(onSaveLoader).toHaveBeenCalledWith(true, { id: 'LD0009', panel: 'SP', kind: '搬入口', input: 'bare', output: 'bare', capacity: 1 });

    click(byText(row(container, 'LD0009'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, 'ローダーを消す'));
    expect(onDeleteLoader).toHaveBeenCalledWith('LD0009');
  });
});

describe('ToolSettingsPage（装置のワーク）', () => {
  const twoDevices: DeviceConfig[] = [...devices, { id: 'BB0001', panel: 'D2', slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind: 'BB' }];

  it('登録してある装置を並べ、ワークの設定がない装置は形を選び持てる数を入れて決める', async () => {
    const { container, onSaveDeviceWork } = setup({ devices: twoDevices });
    click(tab(container, '装置のワーク'));
    expect(row(container, 'BB0001').textContent).toContain('扱わない');

    click(byText(row(container, 'BB0001'), '決める'));
    const d = dialog(container);
    expect(input(d, '持てる数').value).toBe('1');
    expect(d.textContent).toContain('受け取る形を選んでください。');
    change(select(d, '受け取る形'), 'bare');
    change(select(d, '出す形'), 'framed');
    change(input(d, '持てる数'), '2');
    await clickAndWait(byText(d, 'ワークの設定を保存する'));

    expect(onSaveDeviceWork).toHaveBeenCalledWith(false, { device: 'BB0001', input: 'bare', output: 'framed', capacity: 2 });
  });

  it('ワークの設定がある装置は変えて外せ、装置のタブでは消せない', async () => {
    const { container, onSaveDeviceWork, onDeleteDeviceWork } = setup({
      devices: twoDevices,
      deviceWorkSettings: [{ device: 'BB0001', input: 'framed', output: 'framed', capacity: 3 }],
    });
    click(tab(container, '装置のワーク'));
    const r = row(container, 'BB0001');
    expect(r.textContent).toContain('フレームに載っている');
    expect(r.textContent).toContain('3');

    click(byText(r, '変える'));
    change(input(dialog(container), '持てる数'), '4');
    await clickAndWait(byText(dialog(container), 'ワークの設定を保存する'));
    expect(onSaveDeviceWork).toHaveBeenCalledWith(true, { device: 'BB0001', input: 'framed', output: 'framed', capacity: 4 });

    click(byText(row(container, 'BB0001'), '外す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, 'ワークの設定を外す'));
    expect(onDeleteDeviceWork).toHaveBeenCalledWith('BB0001');

    click(tab(container, '装置'));
    expect(byText(row(container, 'BB0001'), '消す').disabled).toBe(true);
  });
});

describe('ToolSettingsPage（消耗品の構成）', () => {
  it('削除だけを許可したロールは加工の種類を加えられない。加工の種類は変えられないので「変える」を出さない', () => {
    const { container } = setup({ permissions: new Set(['processTypeDelete']) });
    expect(byText(container, '加工の種類を加える').disabled).toBe(true);
    const row1 = row(container, '[加工A]');
    expect(byText(row1, '変える')).toBeUndefined();
    expect(row1.textContent).toContain('グラインダーホイール');
  });

  it('加工の種類は名前だけを入れて加える', async () => {
    const { container, onAddProcessKind } = setup();

    click(byText(container, '加工の種類を加える'));
    const d = dialog(container);
    change(input(d, '加工の種類の名前'), '[加工A]');
    expect(d.textContent).toContain('[加工A] は、もう登録してあります。');
    change(input(d, '加工の種類の名前'), '[加工C]');
    expect(input(d, 'キャリアの種類')).toBeNull();
    await clickAndWait(byText(d, '加工の種類を保存する'));

    expect(onAddProcessKind).toHaveBeenCalledWith('[加工C]');
  });

  it('断られたら、表の上に理由を出し、送っている間は押せない', async () => {
    let answer: (text: string | null) => void = () => {};
    const onDeleteProcessKind = vi.fn(() => new Promise<string | null>((resolve) => (answer = resolve)));
    const { container } = setup({ onDeleteProcessKind, processKinds: [...processKinds, { name: '[加工C]' }] });

    click(byText(row(container, '[加工C]'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, '加工の種類を消す'));
    expect(byText(container, '加工の種類を加える').disabled).toBe(true);
    await act(async () => {
      answer('その加工の種類に入れた消耗品の種類があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
      await Promise.resolve();
    });

    expect(container.querySelector('[role="alert"]')?.textContent).toBe('その加工の種類に入れた消耗品の種類があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
    expect(byText(container, '加工の種類を加える').disabled).toBe(false);
  });

  it('サーバーとつながっていなければ、加工の種類と品種は変えられず、理由を出す', () => {
    const { container } = setup({ offline: true });

    expect(byText(container, '加工の種類を加える').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、消耗品の構成を加えたり変えたりできません。');
    click(tab(container, '品種'));
    expect(byText(container, '品種を加える').disabled).toBe(true);
    expect(byText(row(container, '[品種A]'), 'ID の対応').disabled).toBe(true);
    click(tab(container, '装置'));
    expect(byText(container, '装置を加える').disabled).toBe(true);
  });

  it('品種は、設定を決めた消耗品の種類から選んで加え、表には消耗品の種類の名前を出す', async () => {
    const { container, onSaveVariety } = setup();

    click(tab(container, '品種'));
    expect(row(container, '[品種A]').textContent).toContain('グラインダーホイール');
    click(byText(container, '品種を加える'));
    const kind = select(dialog(container), '消耗品の種類');
    expect([...kind.options].map((o) => [o.value, o.textContent])).toEqual([
      ['', '選ぶ'],
      ['dicingBlade', 'ダイシングブレード'],
      ['grinderWheel', 'グラインダーホイール'],
    ]);
    change(input(dialog(container), '品種の名前'), '[品種B]');
    change(kind, 'dicingBlade');
    await clickAndWait(byText(dialog(container), '品種を保存する'));

    expect(onSaveVariety).toHaveBeenCalledWith(null, { name: '[品種B]', kind: 'dicingBlade' });
  });

  it('消耗品の種類を入れた加工の種類は品種がなくても消せず、入れていないものは確かめてから消す', async () => {
    const { container, onDeleteProcessKind } = setup({ processKinds: [...processKinds, { name: '[加工C]' }] });

    expect(byText(row(container, '[加工B]'), '消す').disabled).toBe(true);
    expect(row(container, '[加工B]').textContent).toContain('ダイシングブレード を入れているので、消せません。');

    click(byText(row(container, '[加工C]'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, '加工の種類を消す'));
    expect(onDeleteProcessKind).toHaveBeenCalledWith('[加工C]');
  });

  it.each(['arrivalAdd', 'arrivalRemove'] as const)('入庫予定の %s だけを許可すると対応するボタンだけが使える', (permission) => {
    const { container } = setup({ permissions: new Set([permission]) });
    click(tab(container, '品種'));
    click(byText(row(container, '[品種A]'), 'ID の対応'));
    const d = dialog(container);
    change(input(d, '加える ID'), 'T-0103');
    const unused = [...d.querySelectorAll('li')].find((li) => li.textContent?.startsWith('T-0102'))!;
    expect(byText(d, '加える').disabled).toBe(permission !== 'arrivalAdd');
    expect(byText(unused, '外す').disabled).toBe(permission !== 'arrivalRemove');
    expect(byText(container, '品種を加える').disabled).toBe(true);
  });

  it('品種の ID の対応：加えるのと外す。在庫にある ID は外せない', async () => {
    const { container, onAddId, onRemoveId } = setup();

    click(tab(container, '品種'));
    expect(row(container, '[品種A]').textContent).toContain('2');
    click(byText(row(container, '[品種A]'), 'ID の対応'));
    const d = dialog(container);
    const idRow = (id: string) => [...d.querySelectorAll('li')].find((li) => li.textContent?.startsWith(id))!;
    expect(byText(idRow('T-0101'), '外す').disabled).toBe(true);
    await clickAndWait(byText(idRow('T-0102'), '外す'));
    expect(onRemoveId).toHaveBeenCalledWith('[品種A]', 'T-0102');

    change(input(d, '加える ID'), 'T-0101');
    expect(byText(d, '加える').disabled).toBe(true);
    change(input(d, '加える ID'), 'T-0103');
    await clickAndWait(byText(d, '加える'));
    expect(onAddId).toHaveBeenCalledWith('[品種A]', 'T-0103');
  });

  it('装置を加える：ストッカーごとにスロットの数を入れ、ストッカーを加えたり外したりできる', async () => {
    const { container, onSaveDevice } = setup();

    click(tab(container, '装置'));
    click(byText(container, '装置を加える'));
    const d = dialog(container);
    change(input(d, '装置のシリアルナンバー'), 'BB0001');
    change(input(d, '装置の種類（空なら、シリアルナンバーの先頭の2文字）'), '研削');
    expect([...select(d, '受け渡しパネル').options].map((o) => o.value)).toEqual(['', 'D2', 'SP']);
    change(select(d, '受け渡しパネル'), 'D2');
    change(input(d, 'ストッカー1 のスロットの数'), '3');
    click(byText(d, 'ストッカーを加える'));
    change(input(d, 'ストッカー2 のスロットの数'), '4');
    change(input(d, 'ストッカー2 のスロット4 の順位'), '1');
    click(byText(d, 'ストッカーを加える'));
    click(d.querySelector('button[aria-label="ストッカー3 を外す"]')!);
    await clickAndWait(byText(d, '装置を保存する'));

    expect(onSaveDevice).toHaveBeenCalledWith(null, { id: 'BB0001', panel: 'D2', slots: [3, 4], slotRanks: [{ stocker: 2, slot: 4, rank: 1 }], platePlaces: 0, kind: '研削' });
  });

  it('プレートの置き場所だけの装置を加えられる', async () => {
    const { container, onSaveDevice } = setup();

    click(tab(container, '装置'));
    click(byText(container, '装置を加える'));
    const d = dialog(container);
    change(input(d, '装置のシリアルナンバー'), 'DD0001');
    change(select(d, '受け渡しパネル'), 'D2');
    click(d.querySelector('button[aria-label="ストッカー1 を外す"]')!);
    change(input(d, 'プレートの置き場所の枚数'), '3');
    await clickAndWait(byText(d, '装置を保存する'));

    expect(onSaveDevice).toHaveBeenCalledWith(null, { id: 'DD0001', panel: 'D2', slots: [], slotRanks: [], platePlaces: 3, kind: '' });
  });

  it('装置の一覧に、プレートの置き場所の枚数を出す', () => {
    const { container } = setup();

    click(tab(container, '装置'));

    expect(row(container, 'AA0001').textContent).toContain('2枚');
  });

  it('消耗品の種類は加えも消しもせず、決めていないものは決め、決めたものは変える', async () => {
    const { container, onSaveKind } = setup();

    click(tab(container, '消耗品の種類'));
    expect(byText(container, '消耗品の種類を加える')).toBeUndefined();
    expect(byText(row(container, 'ダイシングブレード'), '消す')).toBeUndefined();
    expect(row(container, 'プリカットボード').textContent).toContain('まだ決めていない');
    click(byText(row(container, 'プリカットボード'), '決める'));
    const d = dialog(container);
    expect(d.textContent).toContain('加工の種類を選んでください。');
    change(select(d, '加工の種類'), '[加工B]');
    change(select(d, 'プレートの種類'), '[プレートB]');
    await clickAndWait(byText(d, '消耗品の種類の設定を保存する'));

    expect(onSaveKind).toHaveBeenCalledWith('precutBoard', { carriage: 'plate', processKind: '[加工B]', plate: '[プレートB]' });
  });

  it('品種のある消耗品の種類は、加工の種類を変えられず、キャリアの設定は変えられる', async () => {
    const { container, onSaveKind } = setup();

    click(tab(container, '消耗品の種類'));
    click(byText(row(container, 'グラインダーホイール'), '変える'));
    const d = dialog(container);
    change(select(d, '加工の種類'), '[加工B]');
    expect(d.textContent).toContain('グラインダーホイール の品種があるので、加工の種類を変えられません。');
    change(select(d, '加工の種類'), '[加工A]');
    change(input(d, 'キャリアに入る個数'), '4');
    await clickAndWait(byText(d, '消耗品の種類の設定を保存する'));

    expect(onSaveKind).toHaveBeenCalledWith('grinderWheel', { carriage: 'carrier', processKind: '[加工A]', carrier: '[キャリアA]', capacity: 4 });
  });

  it('プレートの種類を加えて変え、使っているものは消せない', async () => {
    const { container, onSavePlateType } = setup();

    click(tab(container, 'プレートの種類'));
    expect(byText(row(container, '[プレートA]'), '消す').disabled).toBe(true);
    expect(row(container, '[プレートA]').textContent).toContain('ダイシングブレード が使っているので、消せません。');
    expect(byText(row(container, '[プレートB]'), '消す').disabled).toBe(false);
    click(byText(container, 'プレートの種類を加える'));
    change(input(dialog(container), 'プレートの種類の名前'), '[プレートC]');
    change(input(dialog(container), '1枚に載る個数'), '0');
    expect(dialog(container).textContent).toContain('1枚に載る個数を、1 以上の整数で入れてください。');
    change(input(dialog(container), '1枚に載る個数'), '6');
    await clickAndWait(byText(dialog(container), 'プレートの種類を保存する'));

    expect(onSavePlateType).toHaveBeenCalledWith(null, { id: '[プレートC]', capacity: 6 });
  });

  it('プレートを運ぶキャリアの種類を決め、空のプレートの枚数をステーションごとに出す', async () => {
    const { container, onSetPlateCarrier } = setup();

    click(tab(container, 'プレートの種類'));
    expect(container.textContent).toContain('まだ決めていないので、プレートの搬送を頼めません。');
    expect(row(container, '[プレートA]').textContent).toContain('ST0002：3枚');
    change(input(container, 'プレートを運ぶキャリアの種類'), 'plate-carrier');
    await clickAndWait(byText(container, '決める'));

    expect(onSetPlateCarrier).toHaveBeenCalledWith('plate-carrier');
  });

  it('レシピのタブで、入庫したワークに指定するのを上位システムにする', async () => {
    const { container, onSetDesignationSource } = setup();

    click(tab(container, 'レシピ'));
    await act(async () => {
      change(select(container, '入庫したワークに指定するのは'), '上位システム');
      await Promise.resolve();
    });

    expect(onSetDesignationSource).toHaveBeenCalledWith('upstream');
    expect(container.textContent).not.toContain('上位システムとつないでいないので');
  });

  it('上位システムとつながないインテグレーテッドでは、「上位システム」を選べず、わけを1行出す', () => {
    const { container } = setup({ upstreamDesignation: 'noHostLink' });

    click(tab(container, 'レシピ'));

    const options = [...select(container, '入庫したワークに指定するのは').options];
    expect(options.map((o) => [o.text, o.disabled])).toEqual([
      ['画面', false],
      ['上位システム', true],
    ]);
    expect(container.textContent).toContain('上位システムとつないでいないので、「上位システム」は選べません。');
  });

  it('上位システムとつながないのに「上位システム」になっているときは、そのまま見せて「画面」に直せる', async () => {
    const { container, onSetDesignationSource } = setup({ upstreamDesignation: 'noHostLink', workDesignationSource: 'upstream' });

    click(tab(container, 'レシピ'));
    expect(select(container, '入庫したワークに指定するのは').value).toBe('上位システム');
    await act(async () => {
      change(select(container, '入庫したワークに指定するのは'), '画面');
      await Promise.resolve();
    });

    expect(onSetDesignationSource).toHaveBeenCalledWith('screen');
  });

  it('ワークを運ぶキャリアの種類を、形ごとに決める（決めていない形は、運べないと出す）', async () => {
    const { container, onSetWorkCarrier } = setup({ workCarriers: { framed: 'frame-carrier', bare: null } });

    click(tab(container, '装置のワーク'));
    expect(input(container, 'フレームに載っているワークを運ぶキャリアの種類').value).toBe('frame-carrier');
    expect(container.textContent).toContain('まだ決めていないので、そのまま搬送するワークを運べません。');
    expect(container.textContent).not.toContain('まだ決めていないので、フレームに載っているワークを運べません。');
    change(input(container, 'そのまま搬送するワークを運ぶキャリアの種類'), 'bare-carrier');
    const decide = [...container.querySelectorAll<HTMLButtonElement>('button')].filter((b) => b.textContent === '決める');
    await clickAndWait(decide[1]!);

    expect(onSetWorkCarrier).toHaveBeenCalledWith('bare', 'bare-carrier');
  });

  it('装置を消すのを断られたら、表の上に理由を出す', async () => {
    const onDeleteDevice = vi.fn(() => Promise.resolve<string | null>('その装置は、中に消耗品があるか、かかわる搬送があるので、消せませんでした（何も変えていません）。表示を確かめてください。'));
    const { container } = setup({ devices: [{ ...devices[0]!, occupied: [[], []], busy: false }], onDeleteDevice });

    click(tab(container, '装置'));
    click(byText(row(container, 'AA0001'), '消す'));
    await clickAndWait(byText(container.querySelector('[role="alertdialog"]')!, '装置を消す'));

    expect(onDeleteDevice).toHaveBeenCalledWith('AA0001');
    expect(container.querySelector('[role="alert"]')?.textContent).toBe('その装置は、中に消耗品があるか、かかわる搬送があるので、消せませんでした（何も変えていません）。表示を確かめてください。');
  });

  it('装置の一覧に、入れるスロットの優先順位を順位の順に出す', () => {
    const { container } = setup();

    click(tab(container, '装置'));

    expect(row(container, 'AA0001').textContent).toContain('1：ストッカー2 のスロット1、2：ストッカー1 のスロット3');
  });

  it('装置を変える：いまの順位が入っていて、順位が正しくなければ保存できない', async () => {
    const { container, onSaveDevice } = setup();

    click(tab(container, '装置'));
    click(byText(row(container, 'AA0001'), '変える'));
    const d = dialog(container);
    expect(input(d, 'ストッカー2 のスロット1 の順位').value).toBe('1');
    change(input(d, 'ストッカー1 のスロット1 の順位'), '0');
    expect(byText(d, '装置を保存する').disabled).toBe(true);
    expect(d.textContent).toContain('ストッカー1 のスロット1 の順位は、1 以上の整数で入れてください（空なら設定しません）。');
    change(input(d, 'ストッカー1 のスロット1 の順位'), '');
    change(input(d, 'ストッカー1 のスロット3 の順位'), '');
    await clickAndWait(byText(d, '装置を保存する'));

    // プレートの置き場所の枚数は、まだ画面で変えられないので、今の枚数のまま送る
    expect(onSaveDevice).toHaveBeenCalledWith('AA0001', { id: 'AA0001', panel: 'D1', slots: [3, 3], slotRanks: [{ stocker: 2, slot: 1, rank: 1 }], platePlaces: 2, kind: 'ダイサー' }); // 装置の種類は、変えなければ今のまま
  });

  it('装置を変える：ID は変えられず、消耗品があるスロットは減らせない', () => {
    const { container } = setup();

    click(tab(container, '装置'));
    click(byText(row(container, 'AA0001'), '変える'));
    const d = dialog(container);
    expect(input(d, '装置のシリアルナンバー')).toBeNull();
    change(input(d, 'ストッカー2 のスロットの数'), '2');

    expect(byText(d, '装置を保存する').disabled).toBe(true);
    expect(d.textContent).toContain('ストッカー2 のスロット3 に消耗品があるので、減らせません。');
  });

  it('ステーションを加える', async () => {
    const { container, onSaveStation } = setup({ stations: [] });

    click(tab(container, 'ステーション'));
    click(byText(container, 'ステーションを加える'));
    change(input(dialog(container), 'ステーションのシリアルナンバー'), 'ST0002');
    change(select(dialog(container), '受け渡しパネル'), 'D2');
    const kind = (name: string) => [...dialog(container).querySelectorAll('label')].find((l) => l.textContent === name)!.querySelector('input')!;
    expect(dialog(container).textContent).toContain('扱える消耗品の種類を、1つ以上選んでください。');
    click(kind('グラインダーホイール'));
    click(kind('ダイシングブレード'));
    expect(dialog(container).textContent).toContain('運び方の違う消耗品の種類');
    click(kind('グラインダーホイール'));
    click(kind('プリカットボード'));
    await clickAndWait(byText(dialog(container), 'ステーションを保存する'));

    expect(onSaveStation).toHaveBeenCalledWith(null, { id: 'ST0002', panel: 'D2', kinds: ['dicingBlade', 'precutBoard'] });
  });

  it('ステーションの選び方を変えると送り、権限がなければ変えられない', async () => {
    const { container, onSetStationSelection } = setup();
    click(tab(container, 'ステーション'));
    const rule = select(container, '届ける元のステーションの選び方');
    expect(rule.value).toBe('nearest');

    await act(async () => {
      change(rule, 'oldest');
      await Promise.resolve();
    });

    expect(onSetStationSelection).toHaveBeenCalledWith('oldest');
    const viewer = setup({ permissions: new Set(['stationEdit']) });
    click(tab(viewer.container, 'ステーション'));
    expect(select(viewer.container, '届ける元のステーションの選び方').disabled).toBe(true);
  });

  it('開いているタブの版を添えて送る（その場で決める操作は、押したときに出ている版）', async () => {
    const onOperate = vi.fn(() => Promise.resolve<string | null>(null));
    const { container, rerender, page } = setup();
    rerender(page({ onOperate }));
    click(tab(container, 'ステーション'));
    rerender(page({ onOperate, revisions: { ...configurationRevisions, station: 'r-station-2' } }));

    await act(async () => {
      change(select(container, '届ける元のステーションの選び方'), 'oldest');
      await Promise.resolve();
    });

    expect(onOperate).toHaveBeenCalledWith({ kind: 'setStationSelection', rule: 'oldest' }, 'r-station-2');
  });

  it('ステーションの一覧に、扱える消耗品の種類の名前を出す', () => {
    const { container } = setup();

    click(tab(container, 'ステーション'));

    expect(row(container, 'ST0001').textContent).toContain('グラインダーホイール');
  });

  it('ステーションがあっても、まだ加えられる', () => {
    const { container } = setup();

    click(tab(container, 'ステーション'));

    expect(byText(container, 'ステーションを加える').disabled).toBe(false);
  });


  it('管理者でなければ、どの操作も使えず、理由を出す', () => {
    const { container } = setup({ permissions: initialRoles.保守 });

    expect(byText(container, '加工の種類を加える').disabled).toBe(true);
    expect(byText(row(container, '[加工B]'), '消す').disabled).toBe(true);
    expect(container.textContent).toContain('このタブで許可されている構成操作はありません。');
  });
});
