import { screenFetch } from '../../../shared/api/screenSession';

/** 画面の操作の1件（だれが、いつ、何をしたか。docs/screens.md の「9 ユーザーとロールの管理」の「操作の記録」）。 */
export interface OperationEntry {
  readonly id: number;
  readonly at: Date;
  readonly user: string;
  readonly operation: string;
  readonly target: string;
  readonly detail: string;
  readonly succeeded: boolean;
  readonly result: string;
}

export interface OperationPage {
  readonly entries: readonly OperationEntry[];
  readonly hasMore: boolean;
}

/** 絞り込み。日付は「2026-12-22」の形（空なら絞らない）。 */
export interface OperationFilter {
  readonly user: string;
  readonly text: string;
  readonly fromDay: string;
  readonly untilDay: string;
}

export const noFilter: OperationFilter = { user: '', text: '', fromDay: '', untilDay: '' };

/** 日付の 0 時（見ている PC の時刻）。days を足すと、その日数だけあと。 */
function startOf(day: string, days = 0): string {
  const [year = 0, month = 1, date = 1] = day.split('-').map(Number);
  return new Date(year, month - 1, date + days).toISOString();
}

/** サーバーへ送る絞り込み。終わりの日は、その日の終わりまでを含む。before を渡すと、その番号より前（続き）を読む。 */
export function queryOf(filter: OperationFilter, before?: number): string {
  const query = new URLSearchParams();
  if (filter.user.trim() !== '') query.set('user', filter.user.trim());
  if (filter.text.trim() !== '') query.set('text', filter.text.trim());
  if (filter.fromDay !== '') query.set('from', startOf(filter.fromDay));
  if (filter.untilDay !== '') query.set('until', startOf(filter.untilDay, 1));
  if (before !== undefined) query.set('before', String(before));
  return query.toString();
}

export async function fetchOperations(filter: OperationFilter, signal: AbortSignal, before?: number): Promise<OperationPage> {
  const query = queryOf(filter, before);
  const response = await screenFetch('/identity/user/operations' + (query === '' ? '' : '?' + query), { signal, cache: 'no-store' });
  if (response.status === 403) throw new Error('操作の記録を見るには管理者ロールが必要です。');
  if (!response.ok) throw new Error('操作の記録を読み込めませんでした。');
  const body = (await response.json()) as { operations: (Omit<OperationEntry, 'at'> & { at: string })[]; hasMore: boolean };
  return { entries: body.operations.map((entry) => ({ ...entry, at: new Date(entry.at) })), hasMore: body.hasMore };
}

/** よく出る結果の符号の言葉。ここにないものは、符号のまま出す（調べるときの手がかりになるため）。 */
const reasons: Readonly<Record<string, string>> = {
  '400': '入力の誤り',
  '401': 'ログインできない',
  '403': '権限がない',
  '409': '今はできない',
  '429': 'ロック中',
  '500': 'システムの誤り',
  notFound: '見つからない',
  duplicate: '同じ名前がある',
  alreadyRegistered: 'もう登録してある',
  inUse: '使われている',
  stale: 'ほかの人が先に変えた',
  notAllowed: '権限がない',
  hostRole: '上位システムが行う',
  incorrect: '今のパスワードが違う',
};

/** 「できた」か「できなかった（わけ）」。 */
export function resultLabel(entry: Pick<OperationEntry, 'succeeded' | 'result'>): string {
  return entry.succeeded ? 'できた' : `できなかった（${reasons[entry.result] ?? entry.result}）`;
}
