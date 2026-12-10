import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../../testing/render';
import { initialRoles } from '../../features/auth/permissions';
import type { TabContext, ToolSettingsData } from './parts';
import { tabActions, type Tab } from './tabs';
import { NamesTab } from './NamesTab';
import { ProcessTab } from './ProcessTab';
import { DeviceWorkTab } from './DeviceWorkTab';
import { VarietyTab } from './VarietyTab';
import { PlateTab } from './PlateTab';

const data: ToolSettingsData = {
  processKinds: [{ name: 'drill' }],
  kinds: [{ id: 'peeler', name: 'ピーラー', carriage: 'carrier', setup: { carriage: 'carrier', processKind: 'drill', carrier: 'tc', capacity: 4 }, hasVarieties: true }],
  plateTypes: [{ id: 'P-1', capacity: 5, usedBy: [], emptyPlates: [] }],
  plateCarrier: null,
  varieties: [{ name: 'DR-5', kind: 'peeler', ids: ['T-0901', 'T-0101'], stockedIds: ['T-0101'], inUse: true }],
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
  transferPanels: ['D2'],
};

function context(tab: Tab): TabContext {
  const permissions = initialRoles.管理者;
  return { actions: tabActions(tab, permissions), permissions, serverEnabled: true, notice: null, operate: vi.fn() };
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

    expect(c.operate).toHaveBeenCalledWith({ kind: 'addWorkSize', name: '12インチ' });
  });

  it('加工の種類を、確かめてから消す', () => {
    const c = context('process');
    const { container } = render(<ProcessTab data={{ ...data, processKinds: [...data.processKinds, { name: 'saw' }] }} context={c} />);

    click(button(row(container, 'saw'), '消す'));
    click(button(confirm(container), '加工の種類を消す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteProcessKind', name: 'saw' });
  });

  it('装置のワークの設定を外す', () => {
    const c = context('deviceWork');
    const { container } = render(<DeviceWorkTab data={data} context={c} />);

    click(button(row(container, 'BB0001'), '外す'));
    click(button(confirm(container), 'ワークの設定を外す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteDeviceWork', device: 'BB0001' });
  });

  it('品種の ID の対応を外す（送るのは ID だけ）', () => {
    const c = context('variety');
    const { container } = render(<VarietyTab data={data} context={c} />);

    click(button(row(container, 'DR-5'), 'ID の対応'));
    const ids = container.querySelector('[role="dialog"]')!;
    click([...ids.querySelectorAll('li')].find((li) => li.textContent?.includes('T-0901'))!.querySelector('button')!);

    expect(c.operate).toHaveBeenCalledWith({ kind: 'removeId', id: 'T-0901' });
  });

  it('在庫にある ID を隠した品種は、ないとせず「（閲覧の権限がありません）」と出す', () => {
    const hidden = { ...data, varieties: [{ name: 'DR-5', kind: 'peeler', ids: [], stockedIds: [], stockedHidden: true as const, inUse: true }] };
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

    expect(c.operate).toHaveBeenNthCalledWith(1, { kind: 'editPlateType', id: 'P-1', capacity: 6 });
    expect(c.operate).toHaveBeenNthCalledWith(2, { kind: 'setPlateCarrier', carrier: 'pc' });
  });
});
