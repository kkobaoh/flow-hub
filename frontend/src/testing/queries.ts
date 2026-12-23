import { act } from 'react';
import { click } from './render';

/** テストで、画面の部品を探す関数。見つからないときに、何がなかったかわかる例外にするものと、ないことを確かめるもの（query…）を分ける。 */

function found<T>(value: T | null | undefined, what: string): T {
  if (value === null || value === undefined) {
    throw new Error(`${what}がありません`);
  }
  return value;
}

/** その文字のボタン。なければ undefined（出していないことを確かめるとき）。 */
export function queryByText(root: ParentNode, text: string): HTMLButtonElement | undefined {
  return [...root.querySelectorAll('button')].find((b) => b.textContent === text);
}

/** その文字のボタン。 */
export const byText = (root: ParentNode, text: string): HTMLButtonElement => found(queryByText(root, text), `「${text}」のボタン`);

/** その名前のタブ（名前のあとに件数が付いていてもよい）。 */
export const tab = (root: ParentNode, name: string): HTMLButtonElement =>
  found(
    [...root.querySelectorAll<HTMLButtonElement>('[role="tab"]')].find((t) => t.textContent !== null && t.textContent.startsWith(name) && /^\d*$/.test(t.textContent.slice(name.length))),
    `「${name}」のタブ`,
  );

/** 最初の列がその文字の行（なければ、その文字で始まる行）。なければ undefined（消えたことを確かめるとき）。 */
export function queryRow(root: ParentNode, first: string): Element | undefined {
  const rows = [...root.querySelectorAll('tbody tr')].map((row) => ({ row, name: row.querySelector('td, th')?.textContent ?? '' }));
  return (rows.find((r) => r.name === first) ?? rows.find((r) => r.name.startsWith(first)))?.row;
}

/** 最初の列がその文字の行（なければ、その文字で始まる行。「仮の ID」などの札が付くことがあるため）。 */
export const row = (root: ParentNode, first: string): Element => found(queryRow(root, first), `「${first}」の行`);

/** その名前（aria-label）の入力欄。なければ null（出していないことを確かめるとき）。 */
export const queryInput = (root: ParentNode, label: string): HTMLInputElement | null => root.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`);

/** その名前（aria-label）の入力欄。 */
export const input = (root: ParentNode, label: string): HTMLInputElement => found(queryInput(root, label), `「${label}」の入力欄`);

/** その名前（aria-label）の選ぶ欄。 */
export const select = (root: ParentNode, label: string): HTMLSelectElement => found(root.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`), `「${label}」の選ぶ欄`);

/** 押して、送った操作の結果が届くまで待つ。 */
export async function clickAndWait(button: Element): Promise<void> {
  await act(async () => {
    click(button);
    await Promise.resolve();
  });
}
