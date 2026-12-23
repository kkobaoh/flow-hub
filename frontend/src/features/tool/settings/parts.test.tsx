import { describe, expect, it, vi } from 'vitest';
import { click, render } from '../../../testing/render';
import { RowButtons, useDeleteConfirm, useEditDialog, type DeleteCheck, type TabContext } from './parts';

function context(overrides: Partial<TabContext> = {}): TabContext {
  return {
    actions: { canAdd: true, canEdit: true, canDelete: true, allowed: true },
    permissions: new Set(),
    serverEnabled: true,
    notice: null,
    revision: 'r-1',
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

function DeleteProbe({ context: c, check }: { readonly context: TabContext; readonly check?: (name: string) => DeleteCheck }) {
  const confirm = useDeleteConfirm(c, check);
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

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteVariety', name: 'DR-5' }, 'r-1');
    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });

  it('確かめる画面を開いたあとに新しい版が届いても、開いたときの版を添えて送る（そのあいだにほかの人が変えていたら、サーバーが断る）', () => {
    const c = context({ revision: 'r-1' });
    const { container, rerender } = render(<DeleteProbe context={c} />);
    click(button(container, '頼む'));

    rerender(<DeleteProbe context={{ ...c, revision: 'r-2' }} />);
    click(button(container.querySelector('[role="alertdialog"]')!, '品種を消す'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'deleteVariety', name: 'DR-5' }, 'r-1');
  });

  it('消すパーミッションがないか、サーバーへ送れなければ、確かめる画面を出さない', () => {
    const { container } = render(<DeleteProbe context={context({ serverEnabled: false })} />);

    click(button(container, '頼む'));

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
  });

  it('確かめる画面を開いたあとに、送れなくなるか消せない様子になったら、押せなくし、理由を出す', () => {
    const c = context();
    const { container, rerender } = render(<DeleteProbe context={c} />);
    click(button(container, '頼む'));
    const dialog = () => container.querySelector('[role="alertdialog"]')!;

    rerender(<DeleteProbe context={{ ...c, serverEnabled: false }} />);
    expect(button(dialog(), '品種を消す').disabled).toBe(true);
    expect(dialog().textContent).toContain('サーバーとつながっていない');

    rerender(<DeleteProbe context={{ ...c, actions: { ...c.actions, canDelete: false } }} />);
    expect(button(dialog(), '品種を消す').disabled).toBe(true);
    expect(dialog().textContent).toContain('操作権限が必要です');

    rerender(<DeleteProbe context={c} check={() => '消耗品の記録で使っているので、消せません。'} />);
    expect(button(dialog(), '品種を消す').disabled).toBe(true);
    expect(dialog().textContent).toContain('消耗品の記録で使っているので、消せません。');
    click(button(dialog(), '品種を消す'));
    expect(c.operate).not.toHaveBeenCalled();
  });

  it('確かめる画面を開いたあとに、消すものがなくなったら、閉じて知らせる', () => {
    const inform = vi.fn();
    const c = context({ inform });
    const { container, rerender } = render(<DeleteProbe context={c} />);
    click(button(container, '頼む'));

    rerender(<DeleteProbe context={c} check={() => 'gone'} />);

    expect(container.querySelector('[role="alertdialog"]')).toBeNull();
    expect(inform).toHaveBeenCalledWith('DR-5 は、もうありません（ほかの画面で変えられたかもしれません）。消しませんでした。');
    expect(c.operate).not.toHaveBeenCalled();
  });
});

function EditProbe({ context: c }: { readonly context: TabContext }) {
  const [editing, setEditing, save] = useEditDialog(c, (name) => (name === 'DR-5' ? { name } : undefined), (v) => v.name);
  return (
    <>
      <button type="button" onClick={() => setEditing({ target: { name: 'DR-5' } })}>
        開く
      </button>
      {editing !== null && (
        <button
          type="button"
          onClick={() => {
            setEditing(null);
            save({ kind: 'editVariety', name: 'DR-5', consumableKind: 'grinderWheel' });
          }}
        >
          保存する
        </button>
      )}
    </>
  );
}

describe('useEditDialog（加える・変える入力の画面）', () => {
  it('開いたあとに新しい版が届いても、開いたときの版を添えて送る', () => {
    const c = context({ revision: 'r-1' });
    const { container, rerender } = render(<EditProbe context={c} />);
    click(button(container, '開く'));

    rerender(<EditProbe context={{ ...c, revision: 'r-2' }} />);
    click(button(container, '保存する'));

    expect(c.operate).toHaveBeenCalledWith({ kind: 'editVariety', name: 'DR-5', consumableKind: 'grinderWheel' }, 'r-1');
  });

  it('閉じて開き直したら、開き直したときの版を添える', () => {
    const c = context({ revision: 'r-1' });
    const { container, rerender } = render(<EditProbe context={c} />);
    click(button(container, '開く'));
    click(button(container, '保存する'));

    rerender(<EditProbe context={{ ...c, revision: 'r-2' }} />);
    click(button(container, '開く'));
    click(button(container, '保存する'));

    expect(c.operate).toHaveBeenLastCalledWith({ kind: 'editVariety', name: 'DR-5', consumableKind: 'grinderWheel' }, 'r-2');
  });
});
