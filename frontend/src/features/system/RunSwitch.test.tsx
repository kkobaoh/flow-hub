import { describe, expect, it, vi } from 'vitest';
import { click, pressKey, render } from '../../testing/render';
import { RunSwitch } from './RunSwitch';

function buttonByText(root: ParentNode, text: string): HTMLButtonElement {
  const found = [...root.querySelectorAll('button')].find((b) => b.textContent === text);
  if (!found) {
    throw new Error(`「${text}」のボタンがありません`);
  }
  return found;
}

const dialog = (c: HTMLElement) => c.querySelector<HTMLElement>('[role="alertdialog"]');

describe('RunSwitch', () => {
  it('今の運転状態の側のボタンを、押されている状態にする', () => {
    const { container, rerender } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={() => {}} />);

    expect(buttonByText(container, 'スタート').getAttribute('aria-pressed')).toBe('true');
    expect(buttonByText(container, '停止').getAttribute('aria-pressed')).toBe('false');

    rerender(<RunSwitch run="stopped" blocked={null} onStart={() => {}} onStop={() => {}} />);
    expect(buttonByText(container, 'スタート').getAttribute('aria-pressed')).toBe('false');
    expect(buttonByText(container, '停止').getAttribute('aria-pressed')).toBe('true');
  });

  it('運転中に「停止」を押すと、確かめる画面を出し、「停止する」で停止する', () => {
    const onStop = vi.fn();
    const { container } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={onStop} />);

    click(buttonByText(container, '停止'));
    const d = dialog(container);
    expect(d?.textContent).toContain('運転を停止しますか');
    expect(d?.textContent).toContain('一時停止');
    expect(onStop).not.toHaveBeenCalled();

    click(buttonByText(d!, '停止する'));
    expect(onStop).toHaveBeenCalledTimes(1);
    expect(dialog(container)).toBeNull();
  });

  it('停止中に「スタート」を押すと、確かめる画面を出し、「スタートする」でスタートする', () => {
    const onStart = vi.fn();
    const { container } = render(<RunSwitch run="stopped" blocked={null} onStart={onStart} onStop={() => {}} />);

    click(buttonByText(container, 'スタート'));
    expect(dialog(container)?.textContent).toContain('運転をスタートしますか');

    click(buttonByText(dialog(container)!, 'スタートする'));
    expect(onStart).toHaveBeenCalledTimes(1);
  });

  it('「やめる」か Esc で、何もせずに閉じる', () => {
    const onStop = vi.fn();
    const { container } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={onStop} />);

    click(buttonByText(container, '停止'));
    click(buttonByText(dialog(container)!, 'やめる'));
    expect(dialog(container)).toBeNull();

    click(buttonByText(container, '停止'));
    pressKey(dialog(container)!, 'Escape');
    expect(dialog(container)).toBeNull();

    expect(onStop).not.toHaveBeenCalled();
  });

  it('今と同じ側を押しても、何もしない', () => {
    const { container } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={() => {}} />);

    click(buttonByText(container, 'スタート'));

    expect(dialog(container)).toBeNull();
  });

  it('確かめる画面を開いたら、「やめる」に焦点を置く（押しまちがえて実行しないように）', () => {
    const { container } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={() => {}} />);

    click(buttonByText(container, '停止'));

    expect(document.activeElement?.textContent).toBe('やめる');
  });

  it('押せないときは、どちらのボタンも押せず、確かめる画面も出さない', () => {
    const onStop = vi.fn();
    const { container } = render(<RunSwitch run="running" blocked="offline" onStart={() => {}} onStop={onStop} />);

    expect(buttonByText(container, 'スタート').disabled).toBe(true);
    expect(buttonByText(container, '停止').disabled).toBe(true);
    click(buttonByText(container, '停止'));
    expect(dialog(container)).toBeNull();
  });

  it('運転状態がわからないときは、どちらも押されていない形にし、押せない', () => {
    const { container } = render(<RunSwitch run="unknown" blocked={null} onStart={() => {}} onStop={() => {}} />);

    expect(buttonByText(container, 'スタート').getAttribute('aria-pressed')).toBe('false');
    expect(buttonByText(container, '停止').getAttribute('aria-pressed')).toBe('false');
    expect(buttonByText(container, 'スタート').disabled).toBe(true);
    expect(buttonByText(container, '停止').disabled).toBe(true);
  });

  it('パーミッションがなくて押せないときは、その理由を出す', () => {
    const both = render(<RunSwitch run="running" blocked={null} canStart={false} canStop={false} onStart={() => {}} onStop={() => {}} />);
    expect(both.container.textContent).toContain('運転の切り替えには、操作権限が必要です。');

    const stopOnly = render(<RunSwitch run="running" blocked={null} canStart={false} onStart={() => {}} onStop={() => {}} />);
    expect(stopOnly.container.textContent).toContain('スタートには、操作権限が必要です。');

    const all = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={() => {}} />);
    expect(all.container.textContent).not.toContain('操作権限が必要です');
  });

  it.each([
    ['running', 'offline', 'サーバーとつながっていないので、切り替えられません。'],
    ['running', 'sending', '切り替えを送って、結果を待っています。'],
    ['unknown', 'offline', 'サーバーとつながっていないので、切り替えられません。'],
    ['unknown', null, '運転状態がまだ届いていないので、切り替えられません。'],
    ['running', null, undefined],
  ] as const)('運転状態が %s、送れないわけが %s なら、押せない理由を出す', (run, blocked, reason) => {
    const { container } = render(<RunSwitch run={run} blocked={blocked} onStart={() => {}} onStop={() => {}} />);

    expect(container.querySelector('[data-run-switch-note]')?.textContent).toBe(reason);
  });

  it('つながっていなくても、どちらの権限もなければ、権限の理由を出す', () => {
    const { container } = render(<RunSwitch run="running" blocked="offline" canStart={false} canStop={false} onStart={() => {}} onStop={() => {}} />);

    expect(container.querySelector('[data-run-switch-note]')?.textContent).toBe('運転の切り替えには、操作権限が必要です。');
  });

  it('確かめる画面を開いているあいだに、ほかの人が先に切り替えたら、確かめる画面を閉じて送らない', () => {
    const onStop = vi.fn();
    const { container, rerender } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={onStop} />);
    click(buttonByText(container, '停止'));

    rerender(<RunSwitch run="stopped" blocked={null} onStart={() => {}} onStop={onStop} />);

    expect(dialog(container)).toBeNull();
    expect(onStop).not.toHaveBeenCalled();
  });

  it('確かめる画面を開いているあいだに押せなくなったら、確かめる画面を閉じる', () => {
    const onStop = vi.fn();
    const { container, rerender } = render(<RunSwitch run="running" blocked={null} onStart={() => {}} onStop={onStop} />);
    click(buttonByText(container, '停止'));

    rerender(<RunSwitch run="running" blocked="offline" onStart={() => {}} onStop={onStop} />);

    expect(dialog(container)).toBeNull();
    expect(onStop).not.toHaveBeenCalled();
  });
});
