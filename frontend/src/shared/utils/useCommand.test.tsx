import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { render } from '../../testing/render';
import { useAreaCommands, useCommand } from './useCommand';

/** フックを描いて、今の中身を読めるようにする。 */
function use() {
  let latest: ReturnType<typeof useCommand<string>> | null = null;
  function Probe() {
    latest = useCommand();
    return null;
  }
  render(<Probe />);
  return () => latest!;
}

describe('useCommand（送って、断られたら理由を出す）', () => {
  it('結果を待つあいだは sending にし、断られたら理由を出して、受け付けの処理は呼ばない', async () => {
    const current = use();
    const onAccepted = vi.fn();
    let answer: (refused: string | null) => void = () => undefined;
    let sent: Promise<unknown> = Promise.resolve();

    act(() => {
      sent = current().send(() => new Promise((resolve) => (answer = resolve)), onAccepted);
    });
    expect(current().sending).toBe(true);

    await act(async () => {
      answer('使用中です。');
      await sent;
    });
    expect(current()).toMatchObject({ sending: false, notice: '使用中です。' });
    expect(onAccepted).not.toHaveBeenCalled();
  });

  it('受け付けられたら、前の理由を消して、受け付けの処理を呼ぶ', async () => {
    const current = use();
    const onAccepted = vi.fn();
    act(() => current().setNotice('前の理由'));

    await act(() => current().send(async () => null, onAccepted));

    expect(current()).toMatchObject({ sending: false, notice: null });
    expect(onAccepted).toHaveBeenCalledOnce();
  });

  it('操作が例外になっても、押せるように戻す', async () => {
    const current = use();

    await act(async () => {
      await expect(current().send(() => Promise.reject(new Error('落ちた')))).rejects.toThrow('落ちた');
    });

    expect(current().sending).toBe(false);
  });
});

describe('useAreaCommands（欄が複数ある画面）', () => {
  it('どこかの欄で送っているあいだは、どの欄も sending。断られた理由は、送った欄にだけ出し、ほかの欄で送ったら消す', async () => {
    let commands: ReturnType<typeof useAreaCommands<'a' | 'b'>> = () => {
      throw new Error('まだ描いていません。');
    };
    function Probe() {
      commands = useAreaCommands();
      return null;
    }
    render(<Probe />);
    let answer: (refused: string | null) => void = () => undefined;
    act(() => commands('a').send(() => new Promise((resolve) => (answer = resolve))));
    expect([commands('a').sending, commands('b').sending]).toEqual([true, true]);

    await act(async () => answer('使用中です。'));
    expect([commands('a').notice, commands('b').notice, commands('b').sending]).toEqual(['使用中です。', null, false]);

    await act(async () => commands('b').send(async () => null));
    expect(commands('a').notice).toBeNull();
  });
});
