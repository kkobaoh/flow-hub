import { describe, expect, it, vi } from 'vitest';
import { click, render } from '../../testing/render';
import { RowButtons, useDeleteConfirm, type TabContext } from './parts';

function context(overrides: Partial<TabContext> = {}): TabContext {
  return {
    actions: { canAdd: true, canEdit: true, canDelete: true, allowed: true },
    permissions: new Set(),
    serverEnabled: true,
    notice: null,
    operate: vi.fn(),
    ...overrides,
  };
}

const button = (root: Element, text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === text)!;

describe('RowButtons（表の行の「変える」「消す」）', () => {
  it('消せないわけがあれば「消す」を押せなくし、わけを出す', () => {
    const { container } = render(<RowButtons context={context()} reason="使っています" onChange={() => undefined} onDelete={() => undefined} />);

    expect(button(container, '変える').disabled).toBe(false);
    expect(button(container, '消す').disabled).toBe(true);
    expect(container.textContent).toContain('使っています');
  });

  it('消すパーミッションがなければ、わけは出さない。変えるものがなければ「変える」を出さない', () => {
    const { container } = render(
      <RowButtons context={context({ actions: { canAdd: true, canEdit: true, canDelete: false, allowed: true } })} reason="使っています" onChange={null} onDelete={() => undefined} />,
    );

    expect(button(container, '変える')).toBeUndefined();
    expect(button(container, '消す').disabled).toBe(true);
    expect(container.textContent).not.toContain('使っています');
  });

  it('サーバーへ送れないあいだは、どれも押せない。ボタンの名前を変えられる', () => {
    const onChange = vi.fn();
    const { container } = render(<RowButtons context={context({ serverEnabled: false })} reason={null} onChange={onChange} onDelete={() => undefined} changeLabel="決める" />);

    expect(button(container, '決める').disabled).toBe(true);
    expect(button(container, '消す').disabled).toBe(true);
  });
});

function DeleteProbe({ context: c }: { readonly context: TabContext }) {
  const confirm = useDeleteConfirm(c);
  return (
    <>
      <button type="button" onClick={() => confirm.ask('品種', 'DR-5', { kind: 'deleteVariety', name: 'DR-5' })}>
        頼む
      </button>
      {confirm.dialog}
    </>
  );
}

describe('useDeleteConfirm（消す前に確かめる）', () => {
  it('確かめてから、消す操作を送る', () => {
    const c = context();
    const { container } = render(<DeleteProbe context={c} />);

    click(button(container, '頼む'));
    const dialog = container.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('DR-5 を消しますか？');
    click(button(dialog, '品種を消す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteVariety', name: 'DR-5' });
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });

  it('消すパーミッションがないか、サーバーへ送れなければ、確かめる画面を出さない', () => {
    const { container } = render(<DeleteProbe context={context({ serverEnabled: false })} />);

    click(button(container, '頼む'));

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });
});
