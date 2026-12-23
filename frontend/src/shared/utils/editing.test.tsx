import { expect, it } from 'vitest';
import { render } from '../../testing/render';
import { FormDialog } from '../components/forms';
import { EditingContext, useEditing, useEditingRegistry } from './editing';

function Screen({ dialog, draft }: { readonly dialog: boolean; readonly draft: boolean }) {
  const [registry, editing] = useEditingRegistry();
  return (
    <EditingContext.Provider value={registry}>
      <output>{editing ? '編集中' : 'なし'}</output>
      {dialog && (
        <FormDialog title="加える" onCancel={() => {}}>
          <input />
        </FormDialog>
      )}
      <Draft active={draft} />
    </EditingContext.Provider>
  );
}

function Draft({ active }: { readonly active: boolean }) {
  useEditing(active);
  return null;
}

it('入力の画面を開いているあいだと、下書きがあるあいだは編集中とし、すべて終えたら編集中でなくなる', () => {
  const { container, rerender } = render(<Screen dialog={false} draft={false} />);
  const state = () => container.querySelector('output')?.textContent;
  expect(state()).toBe('なし');

  rerender(<Screen dialog draft={false} />);
  expect(state()).toBe('編集中');
  rerender(<Screen dialog draft />);
  rerender(<Screen dialog={false} draft />);
  expect(state()).toBe('編集中');
  rerender(<Screen dialog={false} draft={false} />);
  expect(state()).toBe('なし');
});
