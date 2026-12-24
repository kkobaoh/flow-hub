import { act } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { render } from '../../testing/render';
import { useOpenTarget, type OpenTarget } from './useOpenTarget';

interface Item {
  readonly id: string;
  readonly count: number;
}

function use(first: readonly Item[]) {
  let latest: readonly [OpenTarget<string, Item> | null, (key: string | null) => void] | null = null;
  const onGone = vi.fn();
  function Probe({ items }: { readonly items: readonly Item[] }) {
    latest = useOpenTarget((id: string) => items.find((i) => i.id === id), onGone);
    return null;
  }
  const { rerender } = render(<Probe items={first} />);
  return { opened: () => latest![0], set: (key: string | null) => act(() => latest![1](key)), show: (items: readonly Item[]) => rerender(<Probe items={items} />), onGone };
}

describe('useOpenTarget（開いている画面の相手を、今の様子から引き直す）', () => {
  it('開いたあとに様子が変わったら、変わったあとの相手を返す', () => {
    const t = use([{ id: 'A', count: 1 }]);
    expect(t.opened()).toBeNull();
    t.set('A');
    t.show([{ id: 'A', count: 2 }]);
    expect(t.opened()).toEqual({ key: 'A', target: { id: 'A', count: 2 } });
    expect(t.onGone).not.toHaveBeenCalled();
  });

  it('相手がなくなったら、閉じて1回だけ知らせる。また現れても、開き直さない', () => {
    const t = use([{ id: 'A', count: 1 }]);
    t.set('A');
    t.show([]);
    expect(t.opened()).toBeNull();
    expect(t.onGone).toHaveBeenCalledExactlyOnceWith('A');
    t.show([{ id: 'A', count: 1 }]);
    expect(t.opened()).toBeNull();
    expect(t.onGone).toHaveBeenCalledOnce();
  });

  it('やめて閉じたときは、知らせない', () => {
    const t = use([{ id: 'A', count: 1 }]);
    t.set('A');
    t.set(null);
    t.show([]);
    expect(t.onGone).not.toHaveBeenCalled();
  });
});
