import { describe, expect, it, vi } from 'vitest';
import { change, click, render } from '../testing/render';
import { byText, input, queryByText } from '../testing/queries';
import { initialRoles } from '../features/auth/permissions';
import { FirstMapPage } from './FirstMapPage';

describe('FirstMapPage', () => {
  it('パネルの一辺は空から始め、1 以上の整数を入れるまで始められない', () => {
    const { container } = render(<FirstMapPage permissions={initialRoles.管理者} onStart={vi.fn()} />);
    const start = byText(container, '空のマップから始める');
    expect(input(container, 'パネルの一辺').value).toBe('');
    expect(start.disabled).toBe(true);
    for (const wrong of ['0', '-1', '10.5']) {
      change(input(container, 'パネルの一辺'), wrong);
      expect(start.disabled).toBe(true);
    }
    change(input(container, 'パネルの一辺'), '1');
    expect(start.disabled).toBe(false);
  });

  it('入れた一辺の、パネルのない下書きから始める', () => {
    const onStart = vi.fn();
    const { container } = render(<FirstMapPage permissions={initialRoles.管理者} onStart={onStart} />);
    change(input(container, 'パネルの一辺'), '900');
    click(byText(container, '空のマップから始める'));
    expect(onStart.mock.calls).toEqual([[{ layout: { panelSizeMm: 900, panels: [], connections: [] }, outlines: {} }]]);
  });

  it('マップの編集のパーミッションがなければ、始める欄を出さず、わけを出す', () => {
    const { container } = render(<FirstMapPage permissions={new Set(['viewMapEdit', 'mapPublish'])} onStart={vi.fn()} />);
    expect(queryByText(container, '空のマップから始める')).toBeUndefined();
    expect(container.textContent).toContain('公開中のマップも下書きもありません。');
  });
});
