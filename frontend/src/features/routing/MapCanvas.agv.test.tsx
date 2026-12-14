import { describe, expect, it, vi } from 'vitest';
import { click, hover, pressKey, render } from '../../testing/render';
import { agvId, type AgvOnMap } from '../fleet/agv';
import { MapCanvas } from './MapCanvas';
import { heading, panelId } from './model';
import { sampleLayout } from '../../app/demo/sampleLayout';

const agvs: AgvOnMap[] = [
  { id: agvId('AG0001'), label: '1', panel: panelId('P3'), heading: heading(90), status: { activity: 'moving', charging: 'notCharging', carrierMoving: false } },
  { id: agvId('AG0002'), label: '2', panel: panelId('SB2'), heading: heading(90), status: { activity: 'idle', charging: 'charging', carrierMoving: false } },
];

function marker(container: HTMLElement, id: string): Element {
  const found = container.querySelector(`[data-agv="${id}"]`);
  if (!found) {
    throw new Error(`${id} の印がありません`);
  }
  return found;
}

describe('MapCanvas の AGV', () => {
  it('AGV を、いるパネルの十字に、向きに合わせて描く', () => {
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={agvs} />);

    // P3 は列3・行1 なので、十字は (3500, 1500)
    expect(marker(container, 'AG0001').getAttribute('transform')).toBe('translate(3500 1500) rotate(90)');
  });

  it('押せる印にし、名前と標示灯の状態を読み上げる', () => {
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={agvs} />);
    const m = marker(container, 'AG0002');

    expect(m.getAttribute('role')).toBe('button');
    expect(m.getAttribute('tabindex')).toBe('0');
    expect(m.getAttribute('aria-label')).toBe('AG0002（充電中）');
  });

  it('標示灯の色と点滅を、AGV の状態と、いるパネルの充電ピンから決める', () => {
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={agvs} />);

    const light1 = marker(container, 'AG0001').querySelector('[data-light]');
    expect(light1?.getAttribute('data-light')).toBe('moving');
    expect(light1?.getAttribute('class')).toContain('animate-agv-blink');

    const light2 = marker(container, 'AG0002').querySelector('[data-light]');
    expect(light2?.getAttribute('data-light')).toBe('charging');
    expect(light2?.getAttribute('class')).not.toContain('animate-agv-blink');
  });

  it('押すと、その AGV を選ぶ（Enter と Space でも選べる）', () => {
    const onSelectAgv = vi.fn();
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={agvs} onSelectAgv={onSelectAgv} />);

    click(marker(container, 'AG0001'));
    pressKey(marker(container, 'AG0002'), 'Enter');
    pressKey(marker(container, 'AG0002'), ' ');

    expect(onSelectAgv.mock.calls).toEqual([['AG0001'], ['AG0002'], ['AG0002']]);
  });

  it('選んでいる AGV と、マウスを乗せている AGV を見分けられるようにする', () => {
    const { container } = render(
      <MapCanvas layout={sampleLayout} agvs={agvs} selectedAgv={agvId('AG0001')} highlightedAgv={agvId('AG0002')} />,
    );

    expect(marker(container, 'AG0001').getAttribute('aria-pressed')).toBe('true');
    expect(marker(container, 'AG0001').getAttribute('data-emphasis')).toBe('selected');
    expect(marker(container, 'AG0002').getAttribute('aria-pressed')).toBe('false');
    expect(marker(container, 'AG0002').getAttribute('data-emphasis')).toBe('highlighted');
  });

  it('マウスを乗せたり外したりしたことを知らせる', () => {
    const onHighlightAgv = vi.fn();
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={agvs} onHighlightAgv={onHighlightAgv} />);

    hover(marker(container, 'AG0001'), true);
    hover(marker(container, 'AG0001'), false);

    expect(onHighlightAgv.mock.calls).toEqual([['AG0001'], [null]]);
  });

  it('マップにないパネルにいる AGV は、呼び出す側の誤りとして例外にする', () => {
    const lost: AgvOnMap = { ...agvs[0]!, panel: panelId('ZZ') };

    expect(() => render(<MapCanvas layout={sampleLayout} agvs={[lost]} />)).toThrow(Error);
  });
});

describe('MapCanvas の予約と経路', () => {
  it('予約しているパネルに印を付ける', () => {
    const { container } = render(<MapCanvas layout={sampleLayout} reservedPanels={[panelId('P3'), panelId('P4')]} />);

    expect(container.querySelectorAll('[data-reserved]')).toHaveLength(2);
  });

  it('走る予定の経路を、十字と十字を結んで描く', () => {
    const route = [panelId('P3'), panelId('P4'), panelId('P5'), panelId('P6'), panelId('D1')];
    const { container } = render(<MapCanvas layout={sampleLayout} routes={[route]} />);

    expect(container.querySelectorAll('[data-route]')).toHaveLength(4);
  });

  it('位置がわからない AGV は、マップの下の外に見出しを付けて横一列に描き、向きの印は描かない', () => {
    const onSelect = vi.fn();
    const unplaced = [
      { id: agvId('AG0003'), label: 'AG0003', status: { activity: 'idle', charging: 'unknown', carrierMoving: false } },
      { id: agvId('AG0004'), label: 'AG0004', status: { activity: 'idle', charging: 'unknown', carrierMoving: false } },
    ] as const;
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={agvs} unplacedAgvs={unplaced} onSelectAgv={onSelect} />);

    expect(container.querySelector('[data-unplaced-title]')?.textContent).toBe('位置がわからない AGV');
    const m3 = marker(container, 'AG0003');
    const m4 = marker(container, 'AG0004');
    expect(m3.hasAttribute('data-unplaced')).toBe(true);
    expect(m3.getAttribute('aria-label')).toBe('AG0003（位置がわからない・待機中）');
    expect(m3.querySelector('path')).toBeNull(); // 向きの印がない
    const [x3, y3] = (m3.getAttribute('transform') ?? '').match(/[-\d.]+/g)!.map(Number);
    const [x4, y4] = (m4.getAttribute('transform') ?? '').match(/[-\d.]+/g)!.map(Number);
    expect(y3).toBe(y4);
    expect(x3).toBeLessThan(x4!);
    expect(y3).toBeGreaterThan(4000); // マップ（行0〜3）より下

    click(m4);
    expect(onSelect).toHaveBeenCalledWith('AG0004');
  });

  it('先回りで寄せている AGV には、どの装置のためかの札を付け、読み上げにも入れる', () => {
    const { container } = render(<MapCanvas layout={sampleLayout} agvs={[{ ...agvs[0]!, prepositionFor: 'AA0001' }, agvs[1]!]} />);

    const tag = marker(container, 'AG0001').querySelector('[data-preposition-tag]');
    expect(tag?.textContent).toBe('AA0001 へ先回り');
    expect(marker(container, 'AG0001').getAttribute('aria-label')).toBe('AG0001（走行動作中・AA0001 へ先回り）');
    // 先回りでない AGV は、今までの見た目のまま
    expect(marker(container, 'AG0002').querySelector('[data-preposition-tag]')).toBeNull();
    expect(marker(container, 'AG0002').getAttribute('aria-label')).toBe('AG0002（充電中）');
  });

  it('全体の範囲（viewBox）に、位置がわからない AGV の列まで含める', () => {
    const without = render(<MapCanvas layout={sampleLayout} agvs={agvs} />).container.querySelector('svg')!.getAttribute('viewBox')!;
    const unplaced = [{ id: agvId('AG0003'), label: 'AG0003', status: { activity: 'idle', charging: 'unknown', carrierMoving: false } }] as const;
    const withRow = render(<MapCanvas layout={sampleLayout} agvs={agvs} unplacedAgvs={unplaced} />).container.querySelector('svg')!.getAttribute('viewBox')!;

    const height = (v: string) => Number(v.split(' ')[3]);
    expect(height(withRow)).toBeGreaterThan(height(without));
  });
});
