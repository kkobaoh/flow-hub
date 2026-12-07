import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { equipmentId } from '../features/tool/equipment';
import { panelId } from '../features/routing/model';
import { change, click, render } from '../testing/render';
import { initialRoles } from '../features/auth/permissions';
import type { StationInventory } from '../features/tool/station';
import { StationPage, type StationPageProps } from './StationPage';

const at = new Date('2026-11-20T14:02:00');

const st1: StationInventory = {
  id: equipmentId('ST0001'),
  panel: panelId('ST'),
  summary: [{ variety: '[品種A]', available: 1, reserved: 1, replenishWaiting: 2 }],
  items: [
    { id: 'T-0111', variety: '[品種A]', condition: '新品', receivedAt: at, state: { kind: 'reserved', device: 'AA0001' } },
    { id: 'T-0110', variety: '[品種A]', condition: '新品', receivedAt: at, state: { kind: 'available' } },
    { id: 'X-9001', variety: null, condition: null, receivedAt: at, state: { kind: 'needsCheck', reason: '登録されていない ID として入ってきました。' } },
  ],
  emptyPlates: [],
  plateRequests: [],
};

const st2: StationInventory = {
  id: equipmentId('ST0002'),
  panel: panelId('ST2'),
  summary: [],
  items: [],
  emptyPlates: [{ plateType: 'PL', count: 3 }],
  plateRequests: [
    { request: 4, requestedAt: at, to: 'BB0001 の置き場所2', contents: 'CT-1 1個', state: '応答がない', tone: 'attention', note: 'ステーションを確かめてください。' },
  ],
};

function setup(overrides: Partial<StationPageProps> = {}) {
  const onShip = vi.fn<StationPageProps['onShip']>().mockResolvedValue(null);
  const onFix = vi.fn<StationPageProps['onFix']>().mockResolvedValue(null);
  const view = render(
    <StationPage
      stations={[st1]}
      selected={null}
      varieties={['[品種A]', '[品種B]']}
      permissions={initialRoles.運用}
      offline={false}
      onSelect={() => {}}
      onShip={onShip}
      onFix={onFix}
      {...overrides}
    />,
  );
  return { ...view, onShip, onFix };
}

const byText = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;
const flush = () =>
  act(async () => {
    await Promise.resolve();
  });
const ids = (c: HTMLElement) => [...c.querySelectorAll('[aria-labelledby="items-title"] tbody tr')].map((r) => r.querySelector('td')?.textContent);
const rowOf = (c: HTMLElement, id: string) => [...c.querySelectorAll('[aria-labelledby="items-title"] tbody tr')].find((r) => r.querySelector('td')?.textContent === id)!;

describe('StationPage（ステーションの在庫）', () => {
  it('品種ごとの数を出す', () => {
    const { container } = setup();

    expect(container.querySelector('[aria-labelledby="summary-title"] tbody tr')?.textContent).toBe('[品種A]112');
  });

  it('消耗品を、要確認を上にして ID の順に並べ、要確認だけにも絞れる', () => {
    const { container } = setup();

    expect(ids(container)).toEqual(['X-9001', 'T-0110', 'T-0111']);

    click(byText(container, '要確認だけ（1）'));
    expect(ids(container)).toEqual(['X-9001']);
  });

  it('出庫は、確かめる画面で選んだときだけ頼む', async () => {
    const { container, onShip } = setup();

    click(byText(rowOf(container, 'T-0110'), '出庫する'));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('T-0110');
    click(byText(dialog, '出庫する'));
    await flush();

    expect(onShip).toHaveBeenCalledWith('ST0001', 'T-0110');
  });

  it('届ける予約が付いているものは、届け先を出し、出庫は送ってサーバーが断ったら理由を出す', async () => {
    const onShip = vi.fn<StationPageProps['onShip']>().mockResolvedValue('届ける搬送に AGV を割り当て済みなので、出庫できませんでした。');
    const { container } = setup({ onShip });
    expect(rowOf(container, 'T-0111').textContent).toContain('届ける予約あり（AA0001 へ）');

    click(byText(rowOf(container, 'T-0111'), '出庫する'));
    click(byText(container.querySelector('[role="alertdialog"]')!, '出庫する'));
    await flush();

    expect(onShip).toHaveBeenCalledWith('ST0001', 'T-0111');
    expect(container.querySelector('[aria-labelledby="items-title"] [role="alert"]')?.textContent).toBe('届ける搬送に AGV を割り当て済みなので、出庫できませんでした。');
  });

  it('直すのをサーバーが断ったら、理由を出す', async () => {
    const onFix = vi.fn<StationPageProps['onFix']>().mockResolvedValue('もう要確認ではないので、直しませんでした。');
    const { container } = setup({ onFix });

    click(byText(rowOf(container, 'X-9001'), '確かめて直す'));
    const dialog = container.querySelector('[role="dialog"]')!;
    change(dialog.querySelector<HTMLSelectElement>('select')!, '[品種B]');
    click(dialog.querySelector<HTMLInputElement>('input[value="新品"]')!);
    click(byText(dialog, '直して、要確認を外す'));
    await flush();

    expect(container.querySelector('[aria-labelledby="items-title"] [role="alert"]')?.textContent).toBe('もう要確認ではないので、直しませんでした。');
  });

  it('サーバーとつながっていないときは、出庫も直すのもできず、理由を出す', () => {
    const { container } = setup({ offline: true });

    expect(byText(rowOf(container, 'T-0110'), '出庫する').disabled).toBe(true);
    expect(byText(rowOf(container, 'X-9001'), '確かめて直す').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、出庫も、要確認を直すこともできません。');
  });

  it('要確認の消耗品を直す。品種と新品・中古品を選ぶまで保存できない', async () => {
    const { container, onFix } = setup();

    click(byText(rowOf(container, 'X-9001'), '確かめて直す'));
    const dialog = container.querySelector('[role="dialog"]')!;
    expect(dialog.textContent).toContain('登録されていない ID として入ってきました。');
    const save = byText(dialog, '直して、要確認を外す');
    expect(save.disabled).toBe(true);

    change(dialog.querySelector<HTMLSelectElement>('select')!, '[品種B]');
    expect(save.disabled).toBe(true);
    click(dialog.querySelector<HTMLInputElement>('input[value="中古品"]')!);
    click(save);
    await flush();

    expect(onFix).toHaveBeenCalledWith('ST0001', 'X-9001', { variety: '[品種B]', condition: '中古品' });
    expect(container.querySelector('[role="dialog"]')).toBeNull();
  });

  it('パーミッションがなければ、出庫も直すのもできない', () => {
    const { container } = setup({ permissions: initialRoles.閲覧のみ });

    expect(byText(rowOf(container, 'T-0110'), '出庫する').disabled).toBe(true);
    expect(byText(rowOf(container, 'X-9001'), '確かめて直す').disabled).toBe(true);
    expect(container.textContent).toContain('操作権限が必要です');
  });

  it('プレートを扱うステーションは、空のプレートの枚数と、頼んでいるプレートを出す', () => {
    const { container } = setup({ stations: [st1, st2], selected: 'ST0002' });
    const empty = [...container.querySelectorAll('[aria-labelledby="empty-plate-title"] tbody tr')].map((r) => r.textContent);
    const requests = [...container.querySelectorAll('[aria-labelledby="plate-request-title"] tbody tr')].map((r) => r.textContent);

    expect(empty).toEqual(['PL3']);
    expect(requests).toEqual(['11/20 14:02BB0001 の置き場所2CT-1 1個応答がないステーションを確かめてください。']);
  });

  it('プレートを扱わないステーションには、プレートの欄を出さない', () => {
    const { container } = setup();

    expect(container.querySelector('[aria-labelledby="empty-plate-title"]')).toBeNull();
    expect(container.querySelector('[aria-labelledby="plate-request-title"]')).toBeNull();
  });
});
