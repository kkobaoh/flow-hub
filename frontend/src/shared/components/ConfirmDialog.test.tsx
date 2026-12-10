import { describe, expect, it, vi } from 'vitest';
import { click, render } from '../../testing/render';
import { ConfirmDialog } from './ConfirmDialog';

const button = (root: ParentNode, text: string) => [...root.querySelectorAll('button')].find((b) => b.textContent === text)!;

describe('ConfirmDialog', () => {
  it('押せない理由があるあいだは、実行するボタンを押せなくし、その理由を出す（やめるは押せる）', () => {
    const onConfirm = vi.fn();
    const onCancel = vi.fn();
    const { container, rerender } = render(
      <ConfirmDialog title="取りやめますか？" body="" confirmLabel="取りやめる" tone="danger" blocked="サーバーとつながっていないので、送れません。" onConfirm={onConfirm} onCancel={onCancel} />,
    );

    expect(button(container, '取りやめる').disabled).toBe(true);
    expect(container.textContent).toContain('サーバーとつながっていないので、送れません。');
    click(button(container, '取りやめる'));
    expect(onConfirm).not.toHaveBeenCalled();
    click(button(container, 'やめる'));
    expect(onCancel).toHaveBeenCalledTimes(1);

    // つながり直したら、押せるようになる
    rerender(<ConfirmDialog title="取りやめますか？" body="" confirmLabel="取りやめる" tone="danger" blocked={null} onConfirm={onConfirm} onCancel={onCancel} />);
    expect(button(container, '取りやめる').disabled).toBe(false);
    expect(container.textContent).not.toContain('つながっていない');
  });
});
