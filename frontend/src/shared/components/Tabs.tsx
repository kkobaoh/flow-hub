import type { ReactNode } from 'react';

/** 画面の上に並べるタブ（下線つき）。中身は、呼ぶ側が選ばれたタブを見て出す。 */
export function Tabs<K extends string>({
  label,
  tabs,
  current,
  onSelect,
}: {
  /** 読み上げる名前（「登録するもの」など）。 */
  readonly label: string;
  /** タブのキーと名前（並べる順）。名前には、件数の札などを添えてよい。 */
  readonly tabs: readonly (readonly [K, ReactNode])[];
  readonly current: K;
  readonly onSelect: (key: K) => void;
}) {
  return (
    <div role="tablist" aria-label={label} className="flex flex-wrap gap-1 border-b-2 border-line">
      {tabs.map(([key, name]) => (
        <button
          key={key}
          type="button"
          role="tab"
          aria-selected={current === key}
          onClick={() => onSelect(key)}
          className={`-mb-0.5 flex min-h-12 items-center gap-2 border-b-3 px-4.5 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-focus ${current === key ? 'border-graphite text-graphite' : 'border-transparent text-ink-muted'}`}
        >
          {name}
        </button>
      ))}
    </div>
  );
}
