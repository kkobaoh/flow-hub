import { say, sayEach, parseLocalizedText } from '../../../shared/i18n/language';
import { needsPermission } from '../../../shared/utils/sendBlocked';
import { screenFetch } from '../../../shared/api/screenSession';
import { startOfDay } from '../../../shared/utils/dateTime';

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

/** サーバーへ送る絞り込み。終わりの日は、その日の終わりまでを含む。before を渡すと、その番号より前（続き）を読む。 */
export function queryOf(filter: OperationFilter, before?: number): string {
  const query = new URLSearchParams();
  if (filter.user.trim() !== '') query.set('user', filter.user.trim());
  if (filter.text.trim() !== '') query.set('text', filter.text.trim());
  if (filter.fromDay !== '') query.set('from', startOfDay(filter.fromDay).toISOString());
  if (filter.untilDay !== '') query.set('until', startOfDay(filter.untilDay, 1).toISOString());
  if (before !== undefined) query.set('before', String(before));
  return query.toString();
}

export async function fetchOperations(filter: OperationFilter, signal: AbortSignal, before?: number): Promise<OperationPage> {
  const query = queryOf(filter, before);
  const response = await screenFetch('/identity/user/operations' + (query === '' ? '' : '?' + query), { signal, cache: 'no-store' });
  if (response.status === 403) throw new Error(needsPermission(say({ ja: '操作の記録の閲覧', en: 'Viewing the operation log' })));
  if (!response.ok) throw new Error(say({ ja: '操作の記録を読み込めませんでした。', en: 'The operation log could not be loaded.' }));
  const body = (await response.json()) as { operations: (Omit<OperationEntry, 'at' | 'operation'> & { at: string; operation: unknown })[]; hasMore: boolean };
  return { entries: body.operations.map((entry) => ({ ...entry, at: new Date(entry.at), operation: say(parseLocalizedText(entry.operation, '操作の名前')) })), hasMore: body.hasMore };
}

/** よく出る結果の符号の言葉。ここにないものは、符号のまま出す（調べるときの手がかりになるため）。 */
const reasons: Readonly<Record<string, string>> = sayEach({
  '400': { ja: '入力の誤り', en: 'invalid input' },
  '401': { ja: 'ログインできない', en: 'cannot log in' },
  '403': { ja: '権限がない', en: 'no permission' },
  '409': { ja: '今はできない', en: 'not possible now' },
  '429': { ja: 'ロック中', en: 'locked' },
  '500': { ja: 'システムの誤り', en: 'system error' },
  notFound: { ja: '見つからない', en: 'not found' },
  duplicate: { ja: '同じ名前がある', en: 'same name exists' },
  alreadyRegistered: { ja: 'もう登録してある', en: 'already registered' },
  inUse: { ja: '使われている', en: 'in use' },
  stale: { ja: 'ほかの人が先に変えた', en: 'changed by someone else first' },
  notAllowed: { ja: '権限がない', en: 'no permission' },
  hostRole: { ja: '上位システムが行う', en: 'handled by the host system' },
  incorrect: { ja: '今のパスワードが違う', en: 'wrong current password' },
});

/** 「できた」か「できなかった（わけ）」。 */
export function resultLabel(entry: Pick<OperationEntry, 'succeeded' | 'result'>): string {
  return entry.succeeded ? say({ ja: 'できた', en: 'Done' }) : say({ ja: `できなかった（${reasons[entry.result] ?? entry.result}）`, en: `Not done (${reasons[entry.result] ?? entry.result})` });
}
