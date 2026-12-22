import { describe, expect, it, vi } from 'vitest';
import { change, click, hover, render } from '../../testing/render';
import { demoAgvs, demoEquipment } from '../../app/demo/demo';
import { ListPanel, type ConsumableHit, type ListPanelProps } from './ListPanel';

const hits: ConsumableHit[] = [
  { id: 'T-0110', variety: '[品種A]', condition: '新品', where: 'ST0001', status: '届けられる', at: { kind: 'equipment', id: 'ST0001' } },
  { id: 'T-0101', variety: '[品種A]', condition: '新品', where: 'AA0001 のストッカー1・スロット1', status: '使える', at: { kind: 'equipment', id: 'AA0001' } },
] as ConsumableHit[];

function props(overrides: Partial<ListPanelProps> = {}): ListPanelProps {
  return {
    agvs: demoAgvs,
    equipment: demoEquipment,
    searchConsumables: (q) => hits.filter((h) => h.id.includes(q.toUpperCase())),
    onSelect: () => {},
    onHighlight: () => {},
    onClose: () => {},
    ...overrides,
  };
}

const rows = (c: HTMLElement) => [...c.querySelectorAll('[data-row]')].map((r) => r.getAttribute('data-row'));
const tab = (c: HTMLElement, label: string) => [...c.querySelectorAll('[role="tab"]')].find((t) => t.textContent === label) as HTMLElement;
const search = (c: HTMLElement) => c.querySelector<HTMLInputElement>('input[type="search"]')!;

describe('ListPanel', () => {
  it('AGV・装置・ステーション・消耗品のタブを出し、最初は AGV を番号の順に並べる', () => {
    const { container } = render(<ListPanel {...props()} />);

    expect([...container.querySelectorAll('[role="tab"]')].map((t) => t.textContent)).toEqual(['AGV', '装置', 'ステーション', '消耗品']);
    expect(rows(container)).toEqual(['AG0001', 'AG0002', 'AG0003']);
  });

  it('緊急停止中などの AGV を上に並べる', () => {
    const agvs = demoAgvs.map((a) => (a.id === 'AG0003' ? { ...a, operation: 'emergencyStopped' as const } : a));
    const { container } = render(<ListPanel {...props({ agvs })} />);

    expect(rows(container)).toEqual(['AG0003', 'AG0001', 'AG0002']);
  });

  it('通信が切れているおそれのある AGV は、そのことを出して上に並べる', () => {
    const agvs = demoAgvs.map((a) => (a.id === 'AG0002' ? { ...a, contactMaybeLost: true } : a));
    const { container } = render(<ListPanel {...props({ agvs })} />);

    expect(rows(container)).toEqual(['AG0002', 'AG0001', 'AG0003']);
    expect(container.querySelector('[data-row="AG0002"]')!.textContent).toContain('通信が切れているおそれ');
    expect(container.querySelector('[data-row="AG0001"]')!.textContent).not.toContain('通信が切れているおそれ');
  });

  it('装置のタブは、気をつけることがあるものを上に並べる', () => {
    const { container } = render(<ListPanel {...props()} />);

    click(tab(container, '装置'));

    expect(rows(container)).toEqual(['AA0001', 'BB0001', 'CC0001']);
    expect(container.textContent).toContain('回収待ち 2、ID 食い違い');
  });

  it('タブごとに、番号や名前で絞り込む。合うものがなければ、そう出す', () => {
    const { container } = render(<ListPanel {...props()} />);

    change(search(container), '2');
    expect(rows(container)).toEqual(['AG0002']);

    change(search(container), '9');
    expect(rows(container)).toEqual([]);
    expect(container.textContent).toContain('「9」に合うものはありません。番号を確かめてください。');

    click(tab(container, 'ステーション'));
    expect(search(container).value).toBe('');
    expect(rows(container)).toEqual(['ST0001']);
  });

  it('消耗品のタブは、ID を入れたときだけ、合うものを ID の順に並べる', () => {
    const { container } = render(<ListPanel {...props()} />);
    click(tab(container, '消耗品'));

    expect(rows(container)).toEqual([]);
    expect(container.textContent).toContain('消耗品の ID を入れると、ある場所をマップで示します。');

    change(search(container), 't-01');
    expect(rows(container)).toEqual(['T-0101', 'T-0110']);
  });

  it('行を押すと選び、マウスを乗せたことを知らせる', () => {
    const onSelect = vi.fn();
    const onHighlight = vi.fn();
    const { container } = render(<ListPanel {...props({ onSelect, onHighlight })} />);
    const agv2 = container.querySelector('[data-row="AG0002"]')!;

    hover(agv2, true);
    hover(agv2, false);
    click(agv2);
    click(tab(container, '消耗品'));
    change(search(container), 'T-0101');
    click(container.querySelector('[data-row="T-0101"]')!);

    // 3つめの null は、タブを切り替えたときに、前のタブで乗せていたものを外す知らせ
    expect(onHighlight.mock.calls).toEqual([[{ kind: 'agv', id: 'AG0002' }], [null], [null]]);
    expect(onSelect.mock.calls).toEqual([[{ kind: 'agv', id: 'AG0002' }], [{ kind: 'consumable', id: 'T-0101' }]]);
  });
});
