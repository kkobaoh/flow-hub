import { isRecord, text, texts } from '../../shared/api/wire';
import { isPermission, type Permission } from './permissions';

/** ログインしている人の情報（サーバーの /identity/user/account の中身）。 */
export interface AccountData {
  readonly userId: string;
  readonly roleName: string;
  readonly permissions: readonly Permission[];
  /** サーバーの地域（IANA の名前。例：Asia/Tokyo）。わからなければ null。 */
  readonly timeZone: string | null;
}

/**
 * 本人情報を読む。形が正しくなければ例外にする（権限がわからないまま、画面を使わせない）。
 * この画面が知らないパーミッションは、使う所がないので外す（サーバーのほうが新しくても、画面は開ける）。
 */
export function parseAccount(value: unknown): AccountData {
  if (!isRecord(value)) {
    throw new TypeError('本人情報の形が正しくありません。');
  }
  return {
    userId: text(value.userId, 'ユーザー ID'),
    roleName: text(value.roleName, 'ロールの名前'),
    permissions: texts(value.permissions, 'パーミッション').filter(isPermission),
    timeZone: value.timeZone === null || value.timeZone === undefined ? null : text(value.timeZone, 'サーバーの地域'),
  };
}
