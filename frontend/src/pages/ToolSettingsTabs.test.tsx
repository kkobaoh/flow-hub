import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { initialRoles } from '../features/auth/permissions';
import type { TabContext, ToolSettingsData } from '../features/tool/settings/parts';
import { tabActions, type Tab } from '../features/tool/settings/tabs';
import { NamesTab } from '../features/work/settings/NamesTab';
import { ProcessTab } from '../features/tool/settings/ProcessTab';
import { DeviceWorkTab } from '../features/work/settings/DeviceWorkTab';
import { VarietyTab } from '../features/tool/settings/VarietyTab';
import { PlateTab } from '../features/tool/settings/PlateTab';
import { DeviceTab } from '../features/tool/settings/DeviceTab';
import { StationTab } from '../features/tool/settings/StationTab';
import { LoaderTab } from '../features/work/settings/LoaderTab';
import { RecipeTab } from '../features/work/settings/RecipeTab';
import { KindTab } from '../features/tool/settings/KindTab';

const data: ToolSettingsData = {
  processKinds: [{ name: 'drill' }],
  kinds: [{ id: 'grinderWheel', name: 'グラインダーホイール', carriage: 'carrier', setup: { carriage: 'carrier', processKind: 'drill', carrier: 'tc', capacity: 4 }, hasVarieties: true }],
  plateTypes: [{ id: 'P-1', capacity: 5, usedBy: [], emptyPlates: [] }],
  plateCarrier: null,
  varieties: [{ name: 'DR-5', kind: 'grinderWheel', ids: ['T-0901', 'T-0101'], stockedIds: ['T-0101'], inUse: true }],
  devices: [{ id: 'BB0001', panel: 'D2', slots: [], occupied: [], busy: false, ranks: [], platePlaces: 0, kind: '' }],
  stations: [],
  stationSelection: 'nearest',
  workSizes: ['8インチ'],
  frameTypes: [],
  deviceWorkSettings: [{ device: 'BB0001', input: 'framed', output: 'framed', capacity: 1 }],
  loaders: [],
  recipes: [],
  workCarriers: { framed: null, bare: null },
  workDesignationSource: 'screen',
  upstreamDesignation: 'selectable',
  transferPanels: ['D2'],
};

function context(tab: Tab): TabContext {
  const permissions = initialRoles.管理者;
  return { actions: tabActions(tab, permissions), permissions, serverEnabled: true, notice: null, revision: `r-${tab}`, operate: vi.fn() };
}

const button = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const row = (root: Element, first: string) => [...root.querySelectorAll('tbody tr')].find((r) => r.querySelector('td')?.textContent === first)!;
const confirm = (root: Element) => root.querySelector('[role="alertdialog"]')!;

describe('消耗品の構成のタブの部品は、操作を ConfigurationCommand で送る', () => {
  it('ワークのサイズ（名前だけのタブ）を加える', async () => {
    const c = context('workSize');
    const { container } = render(<NamesTab data={data} context={c} which="workSize" />);

    click(button(container, 'ワークのサイズを加える'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="ワークのサイズの名前"]')!, ' 12インチ ');
    await act(async () => click(button(container, 'ワークのサイズを保存する')));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'addWorkSize', name: '12インチ' }, 'r-workSize');
  });

  it('加工の種類を、確かめてから消す', () => {
    const c = context('process');
    const { container } = render(<ProcessTab data={{ ...data, processKinds: [...data.processKinds, { name: 'saw' }] }} context={c} />);

    click(button(row(container, 'saw'), '消す'));
    click(button(confirm(container), '加工の種類を消す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteProcessKind', name: 'saw' }, 'r-process');
  });

  it('装置のワークの設定を外す', () => {
    const c = context('deviceWork');
    const { container } = render(<DeviceWorkTab data={data} context={c} />);

    click(button(row(container, 'BB0001'), '外す'));
    click(button(confirm(container), 'ワークの設定を外す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteDeviceWork', device: 'BB0001' }, 'r-deviceWork');
  });

  it('品種の ID の対応を外す（送るのは ID だけ）', () => {
    const c = context('variety');
    const { container } = render(<VarietyTab data={data} context={c} />);

    click(button(row(container, 'DR-5'), 'ID の対応'));
    const ids = container.querySelector('[role="dialog"]')!;
    click([...ids.querySelectorAll('li')].find((li) => li.textContent?.includes('T-0901'))!.querySelector('button')!);

    expect(c.operate).toHaveBeenCalledWith({ kind: 'removeId', id: 'T-0901' }, 'r-variety');
  });

  it('在庫にある ID を隠した品種は、ないとせず「（閲覧の権限がありません）」と出す', () => {
    const hidden = { ...data, varieties: [{ name: 'DR-5', kind: 'grinderWheel', ids: [], stockedIds: [], stockedHidden: true as const, inUse: true }] };
    const { container } = render(<VarietyTab data={hidden} context={context('variety')} />);

    expect(row(container, 'DR-5').textContent).toContain('0 ＋ 在庫にある ID（閲覧の権限がありません）');
    click(button(row(container, 'DR-5'), 'ID の対応'));
    const ids = container.querySelector('[role="dialog"]')!;
    expect(ids.textContent).toContain('在庫にある ID（閲覧の権限がありません）');
    expect(ids.textContent).not.toContain('まだ ID を対応させていません。');
  });

  it('プレートの種類を変えるときは editPlateType、プレートを運ぶキャリアは setPlateCarrier で送る', () => {
    const c = context('plate');
    const { container } = render(<PlateTab data={data} context={c} />);

    click(button(row(container, 'P-1'), '変える'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="1枚に載る個数"]')!, '6');
    click(button(container, 'プレートの種類を保存する'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="プレートを運ぶキャリアの種類"]')!, 'pc');
    click(button(container, '決める'));

    expect(c.operate).toHaveBeenNthCalledWith(1, { kind: 'editPlateType', id: 'P-1', capacity: 6 }, 'r-plate');
    expect(c.operate).toHaveBeenNthCalledWith(2, { kind: 'setPlateCarrier', carrier: 'pc' }, 'r-plate');
  });

  it('変える画面は開いたときの版を、その場で決める操作（プレートを運ぶキャリア）は押したときに出ている版を添える', () => {
    const c = context('plate');
    const { container, rerender } = render(<PlateTab data={data} context={c} />);
    click(button(row(container, 'P-1'), '変える'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="1枚に載る個数"]')!, '6');

    // 開いているあいだに、ほかの人がこのタブを変えて、新しい版が届いた
    rerender(<PlateTab data={data} context={{ ...c, revision: 'r-plate-2' }} />);
    click(button(container, 'プレートの種類を保存する'));
    change(container.querySelector<HTMLInputElement>('input[aria-label="プレートを運ぶキャリアの種類"]')!, 'pc');
    click(button(container, '決める'));

    expect(c.operate).toHaveBeenNthCalledWith(1, { kind: 'editPlateType', id: 'P-1', capacity: 6 }, 'r-plate');
    expect(c.operate).toHaveBeenNthCalledWith(2, { kind: 'setPlateCarrier', carrier: 'pc' }, 'r-plate-2');
  });

  it('装置のワークの設定を外す確かめる画面も、開いたときの版を添える', () => {
    const c = context('deviceWork');
    const { container, rerender } = render(<DeviceWorkTab data={data} context={c} />);
    click(button(row(container, 'BB0001'), '外す'));

    rerender(<DeviceWorkTab data={data} context={{ ...c, revision: 'r-deviceWork-2' }} />);
    click(button(confirm(container), 'ワークの設定を外す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteDeviceWork', device: 'BB0001' }, 'r-deviceWork');
  });
});

describe('消耗品の構成のタブの入力の画面は、開いたあとに相手がなくなったら、送らずに閉じて知らせる', () => {
  const full: ToolSettingsData = {
    ...data,
    stations: [{ id: 'ST0001', panel: 'D3', busy: false, kinds: ['grinderWheel'] }],
    loaders: [{ id: 'LD0001', panel: 'D4', kind: 'LD', setting: null }],
    recipes: [{ id: 'R1', steps: [[{ device: 'BB0001', data: 'd1' }]] }],
    transferPanels: ['D2', 'D3', 'D4'],
  };
  const gone = (label: string) => `${label} は、もうありません（ほかの画面で変えられたかもしれません）。変えませんでした。`;

  it.each([
    ['装置', 'device', DeviceTab, 'BB0001', '変える', { devices: [], deviceWorkSettings: [] }, 'BB0001'],
    ['ステーション', 'station', StationTab, 'ST0001', '変える', { stations: [] }, 'ST0001'],
    ['ローダー', 'loader', LoaderTab, 'LD0001', '変える', { loaders: [] }, 'LD0001'],
    ['プレートの種類', 'plate', PlateTab, 'P-1', '変える', { plateTypes: [] }, 'P-1'],
    ['レシピ', 'recipe', RecipeTab, 'R1', '変える', { recipes: [] }, 'R1'],
    ['消耗品の種類', 'kind', KindTab, 'グラインダーホイール', '変える', { kinds: [] }, 'グラインダーホイール'],
    ['品種', 'variety', VarietyTab, 'DR-5', '変える', { varieties: [] }, 'DR-5'],
    ['品種の ID の対応', 'variety', VarietyTab, 'DR-5', 'ID の対応', { varieties: [] }, 'DR-5'],
    ['装置のワークの設定', 'deviceWork', DeviceWorkTab, 'BB0001', '変える', { devices: [], deviceWorkSettings: [] }, 'BB0001'],
  ] as const)('%s', (_, tab, Component, first, open, without, label) => {
    const inform = vi.fn();
    const c = { ...context(tab), inform };
    const { container, rerender } = render(<Component data={full} context={c} />);
    click(button(row(container, first), open));
    expect(container.querySelector('[role="dialog"]')).not.toBeNull();

    rerender(<Component data={{ ...full, ...without }} context={c} />);

    expect(container.querySelector('[role="dialog"]')).toBeNull();
    expect(inform).toHaveBeenCalledWith(gone(label));
    expect(c.operate).not.toHaveBeenCalled();
  });

  it('装置のワークの設定を決める画面を開いたあとに、ほかの画面で設定ができたら、送るときは変えるとして送る（入れた値を使う）', () => {
    const c = context('deviceWork');
    const unset = { ...full, deviceWorkSettings: [] };
    const { container, rerender } = render(<DeviceWorkTab data={unset} context={c} />);
    click(button(row(container, 'BB0001'), '決める'));
    const d = () => container.querySelector('[role="dialog"]')!;
    change(d().querySelector<HTMLSelectElement>('select[aria-label="受け取る形"]')!, 'bare');
    change(d().querySelector<HTMLSelectElement>('select[aria-label="出す形"]')!, 'bare');

    rerender(<DeviceWorkTab data={full} context={c} />);
    click(button(d(), 'ワークの設定を保存する'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'editDeviceWork', setting: { device: 'BB0001', input: 'bare', output: 'bare', capacity: 1 } }, 'r-deviceWork');
  });
});
