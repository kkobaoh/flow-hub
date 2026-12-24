import type { KeyboardEvent, SVGProps } from 'react';

/** マップの上のものの目立たせ方。選んでいる、マウスを乗せている、どちらでもない。 */
export type Emphasis = 'selected' | 'highlighted' | 'none';

export function emphasisOf<T>(id: T, selected: T | null, highlighted: T | null): Emphasis {
  return id === selected ? 'selected' : id === highlighted ? 'highlighted' : 'none';
}

/** マップの上の、押して選べるもの（AGV、装置、ステーション）に付ける属性。Enter とスペースでも選べる。 */
export function pressable<T>(
  id: T,
  name: string,
  emphasis: Emphasis,
  onSelect: ((id: T) => void) | undefined,
  onHighlight: ((id: T | null) => void) | undefined,
): SVGProps<SVGGElement> & { readonly 'data-emphasis': Emphasis } {
  return {
    'data-emphasis': emphasis,
    role: 'button',
    tabIndex: 0,
    'aria-label': name,
    'aria-pressed': emphasis === 'selected',
    className: 'cursor-pointer outline-none',
    onClick: () => onSelect?.(id),
    onKeyDown: (e: KeyboardEvent<SVGGElement>) => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        onSelect?.(id);
      }
    },
    onMouseEnter: () => onHighlight?.(id),
    onMouseLeave: () => onHighlight?.(null),
  };
}
