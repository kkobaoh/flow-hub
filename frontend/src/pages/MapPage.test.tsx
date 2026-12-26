import { describe, expect, it, vi } from 'vitest';
import { agvId } from '../features/fleet/agv';
import { heading, panelId } from '../features/routing/model';
import { sampleLayout } from '../app/demo/sampleLayout';
import { change, click, hover, render } from '../testing/render';
import type { AgvDetail } from '../features/fleet/AgvCard';
import { demoConsumables, demoEquipment } from '../app/demo/demo';
import { MapPage, type MapPageProps } from './MapPage';
import type { Message } from '../features/alarm/MessageRail';
import { initialRoles } from '../features/auth/permissions';

const agvs: AgvDetail[] = [
  {
    id: agvId('AG0001'), label: '1', position: { kind: 'onMap', panel: panelId('P3'), heading: heading(90) },
    status: { activity: 'moving', charging: 'notCharging', carrierMoving: false },
    control: 'auto', operation: 'traveling', transport: { label: '#12 ST0001 から AA0001 へ', step: '搬送先へ移動' }, batteryPercent: 72,
  },
  {
    id: agvId('AG0003'), label: '3', position: { kind: 'onMap', panel: panelId('SB'), heading: heading(90) },
    status: { activity: 'idle', charging: 'notCharging', carrierMoving: false },
    control: 'manual', operation: 'idle', transport: null, batteryPercent: 88,
  },
];

const messages: Message[] = [
  { id: 'm1', time: '10:42', title: '予約が取れずに止まっている', detail: 'AG0001 が、パネル P4 へ向かう予約を待っています。', unread: true },
];

const accepted = () => Promise.resolve('accepted' as const);

function props(overrides: Partial<MapPageProps> = {}): MapPageProps {
  return {
    layout: sampleLayout,
    agvs,
    reservedPanels: [],
    routes: [],
    messages,
    run: 'running',
    runSwitchBlocked: null,
    user: { name: '[ユーザー名]', role: '運用' },
    permissions: initialRoles.運用,
    mapVersion: 'マップ 版3（公開済み）',
    destinations: [{ id: panelId('SB'), label: 'SB' }],
    mapViewportSize: { width: 1048, height: 648 },
    onNavigate: () => {},
    onChangePassword: () => {},
    onLogout: () => {},
    onChooseLanguage: () => {},
    onStart: () => {},
    onStop: () => {},
    onMarkAllSeen: () => {},
    onEmergencyStop: () => {},
    onChangeControl: () => {},
    onAlarmClear: () => {},
    onPositionReset: () => {},
    offline: false,
    agvSending: () => false,
    agvNotice: () => null,
    onManualMove: accepted,
    onManualStep: accepted,
    onManualCarrier: accepted,
    equipment: demoEquipment,
    onOpenEquipment: () => {},
    searchConsumables: (q) => demoConsumables.filter((c) => c.id.includes(q.toUpperCase())),
    onOpenConsumable: () => {},
    ...overrides,
  };
}

const marker = (c: HTMLElement, id: string) => c.querySelector(`[data-agv="${id}"]`)!;
const card = (c: HTMLElement) => c.querySelector('[data-agv-card]');

describe('MapPage', () => {
  it('運転権限を外すと運転状態は見えるまま切り替えを押せなくなる', () => {
    const { container, rerender } = render(<MapPage {...props({ permissions: new Set(['systemStart']) })} />);
    const buttons = () => [...container.querySelectorAll<HTMLButtonElement>('[aria-label="運転状態"][role="group"] button')];
    expect(buttons().map(button => button.disabled)).toEqual([false, true]);
    rerender(<MapPage {...props({ permissions: new Set(['systemStop']) })} />);
    expect(buttons().map(button => button.disabled)).toEqual([true, false]);
    rerender(<MapPage {...props({ permissions: new Set(['manualMove']) })} />);
    expect(buttons().map(button => button.disabled)).toEqual([true, true]);
  });

  it('上の帯、マップ、運転の切り替えを出す', () => {
    const { container } = render(<MapPage {...props()} />);

    expect(container.querySelector('header')?.textContent).toContain('FlowHub');
    expect(container.querySelector('svg[aria-label="マップ"]')).not.toBeNull();
    expect(container.querySelector('[role="group"][aria-label="運転状態"]')).not.toBeNull();
  });

  it('まだ見ていないメッセージがあれば、メッセージの列を開いておく。なければ、たたんでおく', () => {
    const withUnread = render(<MapPage {...props()} />);
    expect(withUnread.container.querySelector('#message-rail')).not.toBeNull();

    const none = render(<MapPage {...props({ messages: [] })} />);
    expect(none.container.querySelector('#message-rail')).toBeNull();
  });

  it('メッセージの列は、中身が短くても下の画面が透けないよう、列の全体に背景を塗る', () => {
    const { container } = render(<MapPage {...props()} />);

    expect(container.querySelector('#message-rail')?.classList.contains('bg-paper')).toBe(true);
  });

  it('タブで、メッセージの列を開け閉めする', () => {
    const { container } = render(<MapPage {...props()} />);
    const tab = () => container.querySelector<HTMLButtonElement>('button[aria-controls="message-rail"]')!;

    click(tab());
    expect(container.querySelector('#message-rail')).toBeNull();
    click(tab());
    expect(container.querySelector('#message-rail')).not.toBeNull();
  });

  it('AGV を押すと、その AGV のカードを出す。ほかの AGV を押すと、そのカードに切り替える', () => {
    const { container } = render(<MapPage {...props()} />);

    expect(card(container)).toBeNull();
    click(marker(container, 'AG0001'));
    expect(card(container)?.querySelector('h2')?.textContent).toBe('AG0001');
    expect(marker(container, 'AG0001').getAttribute('aria-pressed')).toBe('true');

    click(marker(container, 'AG0003'));
    expect(card(container)?.querySelector('h2')?.textContent).toBe('AG0003');
  });

  it('閉じるボタンか、カードの外を押すと、カードを閉じる。カードの中を押しても閉じない', () => {
    const { container } = render(<MapPage {...props()} />);

    click(marker(container, 'AG0001'));
    click(card(container)!.querySelector('dl')!);
    expect(card(container)).not.toBeNull();

    click(container.querySelector('header')!);
    expect(card(container)).toBeNull();

    click(marker(container, 'AG0001'));
    click(card(container)!.querySelector('button[aria-label="閉じる"]')!);
    expect(card(container)).toBeNull();
  });

  it('カードの操作を、その AGV のシリアルナンバー を付けて知らせる', () => {
    const onEmergencyStop = vi.fn();
    const { container } = render(<MapPage {...props({ onEmergencyStop })} />);

    click(marker(container, 'AG0001'));
    click([...card(container)!.querySelectorAll('button')].find((b) => b.textContent === '緊急停止')!);

    expect(onEmergencyStop).toHaveBeenCalledWith('AG0001');
  });

  it('保守のロールで、マニュアルの AGV のカードには、マニュアル操作の欄を出す', () => {
    const { container } = render(<MapPage {...props({ permissions: initialRoles.保守, user: { name: '[ユーザー名]', role: '保守' } })} />);

    click(marker(container, 'AG0003'));

    expect(card(container)?.textContent).toContain('マニュアル操作');
    expect(card(container)?.textContent).toContain('この行き先へ動かす');
  });

  it('カードを開いた AGV がカードに隠れるなら、見えるところまでマップを動かし、閉じたら戻す', () => {
    const { container } = render(<MapPage {...props()} />);
    const viewBox = () => container.querySelector('svg[aria-label="マップ"]')?.getAttribute('viewBox');
    const before = viewBox();

    click(marker(container, 'AG0003')); // SB（マップの左の端）にいる
    expect(viewBox()).not.toBe(before);

    click(card(container)!.querySelector('button[aria-label="閉じる"]')!);
    expect(viewBox()).toBe(before);
  });

  it('装置やステーションを押すと、そのカードを出す。AGV を押すと、AGV のカードに切り替える', () => {
    const { container } = render(<MapPage {...props()} />);

    click(container.querySelector('[data-equipment="AA0001"]')!);
    expect(card(container)?.querySelector('h2')?.textContent).toBe('AA0001');
    expect(container.querySelector('[data-equipment="AA0001"]')?.getAttribute('aria-pressed')).toBe('true');

    click(marker(container, 'AG0001'));
    expect(card(container)?.querySelector('h2')?.textContent).toBe('AG0001');
    expect(container.querySelector('[data-equipment="AA0001"]')?.getAttribute('aria-pressed')).toBe('false');
  });

  it('装置のカードから、詳しい画面を開くことを知らせる', () => {
    const onOpenEquipment = vi.fn();
    const { container } = render(<MapPage {...props({ onOpenEquipment })} />);

    click(container.querySelector('[data-equipment="AA0001"]')!);
    click([...card(container)!.querySelectorAll('button')].find((b) => b.textContent === '装置とストッカーを開く')!);

    expect(onOpenEquipment).toHaveBeenCalledWith('devices', 'AA0001');
  });

  it('マップだけを閲覧できる人には設備の詳細と消耗品検索を表示しない', () => {
    const { container } = render(<MapPage {...props({ user: { name: '担当', role: 'マップ', visible: new Set(['viewMap']) } })} />);
    click(container.querySelector('[data-equipment="AA0001"]')!);
    expect(card(container)).toBeNull();
    click(container.querySelector('button[aria-label="一覧"]')!);
    expect([...container.querySelectorAll('[role="tab"]')].map((tab) => tab.textContent)).toEqual(['AGV']);
  });

  it('一覧のボタンで、左に一覧を出す。もう一度押すと閉じる', () => {
    const { container } = render(<MapPage {...props()} />);
    const listButton = () => container.querySelector<HTMLButtonElement>('button[aria-label="一覧"]')!;

    click(listButton());
    expect(card(container)?.querySelector('h2')?.textContent).toBe('一覧');
    expect(listButton().getAttribute('aria-pressed')).toBe('true');

    click(listButton());
    expect(card(container)).toBeNull();
  });

  it('一覧から選んだカードには、一覧に戻るボタンを出す', () => {
    const { container } = render(<MapPage {...props()} />);

    click(container.querySelector('button[aria-label="一覧"]')!);
    click(container.querySelector('[data-row="AG0001"]')!);
    expect(card(container)?.querySelector('h2')?.textContent).toBe('AG0001');

    click(card(container)!.querySelector('button[aria-label="一覧に戻る"]')!);
    expect(card(container)?.querySelector('h2')?.textContent).toBe('一覧');
  });

  it('マップから選んだカードには、一覧に戻るボタンを出さない', () => {
    const { container } = render(<MapPage {...props()} />);

    click(marker(container, 'AG0001'));

    expect(card(container)!.querySelector('button[aria-label="一覧に戻る"]')).toBeNull();
  });

  it('一覧の行にマウスを乗せると、マップの上のそのものを目立たせる', () => {
    const { container } = render(<MapPage {...props()} />);
    click(container.querySelector('button[aria-label="一覧"]')!);

    hover(container.querySelector('[data-row="AG0003"]')!, true);

    expect(marker(container, 'AG0003').getAttribute('data-emphasis')).toBe('highlighted');
  });

  it('消耗品を選ぶと、消耗品のカードを出し、ある場所をマップで目立たせる', () => {
    const onOpenConsumable = vi.fn();
    const { container } = render(<MapPage {...props({ onOpenConsumable })} />);
    click(container.querySelector('button[aria-label="一覧"]')!);
    click([...container.querySelectorAll('[role="tab"]')].find((t) => t.textContent === '消耗品')!);
    change(container.querySelector<HTMLInputElement>('input[type="search"]')!, 'T-0101');

    click(container.querySelector('[data-row="T-0101"]')!);

    expect(card(container)?.querySelector('h2')?.textContent).toBe('T-0101');
    expect(card(container)?.textContent).toContain('AA0001 のストッカー1 のスロット1');
    expect(container.querySelector('[data-equipment="AA0001"]')?.getAttribute('data-emphasis')).toBe('highlighted');

    click([...card(container)!.querySelectorAll('button')].find((b) => b.textContent === 'これまでの動きと手入力を開く')!);
    expect(onOpenConsumable).toHaveBeenCalledWith('T-0101');
  });

  it('選んだ消耗品のカードは、描くたびに今の記録から引き直し、なくなったら「記録にありません」と出す', () => {
    const { container, rerender } = render(<MapPage {...props()} />);
    click(container.querySelector('button[aria-label="一覧"]')!);
    click([...container.querySelectorAll('[role="tab"]')].find((t) => t.textContent === '消耗品')!);
    change(container.querySelector<HTMLInputElement>('input[type="search"]')!, 'T-0101');
    click(container.querySelector('[data-row="T-0101"]')!);

    // 動いた（届いた様子が変わった）
    const moved = demoConsumables.map((c) => (c.id === 'T-0101' ? { ...c, where: 'AG0003 の中', at: { kind: 'agv' as const, id: agvId('AG0003') } } : c));
    rerender(<MapPage {...props({ searchConsumables: (q) => moved.filter((c) => c.id.includes(q.toUpperCase())) })} />);
    expect(card(container)?.textContent).toContain('AG0003 の中');
    expect(marker(container, 'AG0003').getAttribute('data-emphasis')).toBe('highlighted');

    // 消えた（出庫した、消した）
    rerender(<MapPage {...props({ searchConsumables: () => [] })} />);
    expect(card(container)?.querySelector('h2')?.textContent).toBe('T-0101');
    expect(card(container)?.textContent).toContain('T-0101 は、記録にありません。');
    expect(container.querySelector('[data-equipment="AA0001"]')?.getAttribute('data-emphasis')).not.toBe('highlighted');
  });

  it('カードを開いている AGV や装置が様子から消えたら、「もう登録されていません」と出す', () => {
    const { container, rerender } = render(<MapPage {...props()} />);
    click(marker(container, 'AG0003'));

    rerender(<MapPage {...props({ agvs: agvs.filter((a) => a.id !== 'AG0003') })} />);
    expect(card(container)?.querySelector('h2')?.textContent).toBe('AG0003');
    expect(card(container)?.textContent).toContain('AG0003 は、もう登録されていません。');

    rerender(<MapPage {...props()} />);
    click(container.querySelector('[data-equipment="AA0001"]')!);
    rerender(<MapPage {...props({ equipment: demoEquipment.filter((e) => e.id !== 'AA0001') })} />);
    expect(card(container)?.textContent).toContain('AA0001 は、もう登録されていません。');
    click(card(container)!.querySelector('button[aria-label="閉じる"]')!);
    expect(card(container)).toBeNull();
  });

  it('「すべて見たことにする」を知らせる', () => {
    const onMarkAllSeen = vi.fn();
    const { container } = render(<MapPage {...props({ onMarkAllSeen })} />);

    click([...container.querySelectorAll('button')].find((b) => b.textContent === 'すべて見たことにする')!);

    expect(onMarkAllSeen).toHaveBeenCalledTimes(1);
  });
});
