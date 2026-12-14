import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render } from '../../testing/render';
import { ClockContext, useNow } from './clock';

function Probe() {
  return <span>{useNow().toISOString()}</span>;
}

describe('useNow（画面の時計）', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('差し替えた時計の今の時刻を出し、1秒ごとに読み直す', () => {
    let now = new Date('2026-12-15T01:00:00.000Z');
    const { container } = render(
      <ClockContext.Provider value={() => now}>
        <Probe />
      </ClockContext.Provider>,
    );
    expect(container.textContent).toBe('2026-12-15T01:00:00.000Z');

    now = new Date('2026-12-15T01:00:30.000Z');
    expect(container.textContent).toBe('2026-12-15T01:00:00.000Z'); // 読み直すまでは、前のまま
    act(() => {
      vi.advanceTimersByTime(1000);
    });

    expect(container.textContent).toBe('2026-12-15T01:00:30.000Z');
  });

  it('時計を差し替えなければ、端末の時計を使う', () => {
    vi.setSystemTime(new Date('2026-12-15T03:04:05.000Z'));

    const { container } = render(<Probe />);

    expect(container.textContent).toBe('2026-12-15T03:04:05.000Z');
  });

  it('部品を消したら、読み直すのをやめる', () => {
    const clock = vi.fn(() => new Date('2026-12-15T01:00:00.000Z'));
    const view = render(
      <ClockContext.Provider value={clock}>
        <Probe />
      </ClockContext.Provider>,
    );
    view.rerender(null);
    const calls = clock.mock.calls.length;

    act(() => {
      vi.advanceTimersByTime(5000);
    });

    expect(clock.mock.calls.length).toBe(calls);
  });
});
