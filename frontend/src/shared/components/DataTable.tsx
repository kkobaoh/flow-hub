import type { ReactNode } from 'react';
import { th } from './forms';

/** 一覧の表の枠（見出しの行と、狭い幅では横へ送る囲み）。行は、呼ぶ側が children に並べる。 */
export function DataTable({
  columns,
  buttons = null,
  minWidth,
  large = false,
  children,
}: {
  /** 列の見出し。 */
  readonly columns: readonly string[];
  /** 行の終わりにボタンを並べる列があれば、その名前（画面には出さず、読み上げだけに使う）。 */
  readonly buttons?: string | null;
  /** 列をつぶさずに横へ送り始める幅（Tailwind の min-w-…）。 */
  readonly minWidth: string;
  /** 字を少し大きくする。 */
  readonly large?: boolean;
  readonly children: ReactNode;
}) {
  return (
    <div className="relative overflow-x-auto">
      <table className={`w-full ${minWidth} border-collapse ${large ? 'text-[15px]' : 'text-sm'}`}>
        <thead>
          <tr>
            {columns.map((c) => (
              <th key={c} scope="col" className={th}>
                {c}
              </th>
            ))}
            {buttons !== null && (
              <th scope="col" className={th}>
                <span className="sr-only">{buttons}</span>
              </th>
            )}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
    </div>
  );
}
