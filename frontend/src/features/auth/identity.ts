import { say, type Language } from '../../shared/i18n/language';
import { fetchOperations, type OperationFilter, type OperationPage } from '../user-management/api/operationLog';
import { createContext, useContext } from 'react';
import { parseAccount, type AccountData } from './account';
import type { Permission } from './permissions';
import { userLogin } from './api/userLogin';
import type { Duration, PermissionChange } from '../user-management/users';
import {
  addUser,
  changeUserRole,
  deleteRole,
  fetchUserDirectory,
  resetUserPassword,
  saveRole,
  savePermissions,
  setDefaultRole,
  unlockUser,
  type UserDirectory,
} from '../user-management/api/userDirectory';
import { COMMAND_TIMEOUT_MS, sendPost } from '../../shared/api/postCommand';
import { endScreenSession, screenFetch, watchDeniedOperation, watchScreenSession } from '../../shared/api/screenSession';

/** 利用者とロールの管理のポート。断られたときは、理由の文を持つ例外にする。 */
export interface UserDirectoryClient {
  load(signal: AbortSignal): Promise<UserDirectory>;
  saveRole(id: string | null, role: { name: string; timeout: Duration; permissions?: readonly Permission[] }): Promise<void>;
  savePermissions(changes: readonly PermissionChange[]): Promise<void>;
  deleteRole(roleId: string): Promise<void>;
  setDefaultRole(roleId: string): Promise<void>;
  changeUserRole(userId: string, roleId: string): Promise<void>;
  unlockUser(userId: string, lockToken: string): Promise<void>;
  /** ユーザーを加え、仮のパスワードを返す。 */
  addUser(userId: string): Promise<string>;
  /** 仮のパスワードを出し直し、それを返す。 */
  resetUserPassword(userId: string): Promise<string>;
  /** 画面の操作の記録を、新しい順に読む（管理者だけ）。before を渡すと、その番号より前（続き）。 */
  loadOperations(filter: OperationFilter, signal: AbortSignal, before?: number): Promise<OperationPage>;
}

/** 本人とログインのポート。 */
export interface IdentityClient {
  /** ログインしている人の情報を読む（取れなければ例外）。 */
  loadAccount(signal: AbortSignal): Promise<AccountData>;
  /** 画面の言語を選ぶ（本人の設定としてサーバーに残す）。残せなければ、理由の文を持つ例外にする。 */
  chooseLanguage(language: Language): Promise<void>;
  readonly directory: UserDirectoryClient;
  /** ログアウトする。 */
  logout(): Promise<void>;
}

/** 画面のログインの見張りのポート（ログインが切れたら画面を閉じる、権限が足りなかったら本人情報を読み直す）。 */
export interface SessionGuard {
  /** ログインが切れたら stopScreen を呼ぶ。 */
  watchExpired(stopScreen: () => void): void;
  /** 権限が足りずに断られたら handler を呼ぶ。止めるための関数を返す。 */
  watchDenied(handler: () => void): () => void;
  /** 画面を閉じて、ログインの画面へ移る（ログアウトしたあと）。 */
  end(): void;
}

/** 本物の本人とログインのポート（FlowHub.Api の /identity/user/… へ送る）。 */
export const realIdentity: IdentityClient = {
  async loadAccount(signal) {
    const response = await screenFetch('/identity/user/account', { signal, cache: 'no-store' });
    if (!response.ok) {
      throw new Error(say({ ja: '本人情報を取得できませんでした。', en: 'Your account could not be read.' }));
    }
    return parseAccount(await response.json());
  },
  async chooseLanguage(language) {
    const result = await sendPost('', '/identity/user/language', COMMAND_TIMEOUT_MS, { language }, async (response) => (response.ok ? 'chosen' : 'failed'));
    if (result !== 'chosen') {
      throw new Error(say({ ja: '画面の言語を変えられませんでした。もう一度選んでください。', en: 'The language could not be changed. Choose it again.' }));
    }
  },
  directory: { load: fetchUserDirectory, saveRole, savePermissions, deleteRole, setDefaultRole, changeUserRole, unlockUser, addUser, resetUserPassword, loadOperations: fetchOperations },
  async logout() {
    const session = await userLogin.session();
    if (session) {
      await userLogin.logout(session.requestToken);
    }
  },
};

/** 本物のログインの見張り。 */
export const realSession: SessionGuard = { watchExpired: watchScreenSession, watchDenied: watchDeniedOperation, end: endScreenSession };

/** 画面の部品に、本人とログインのポートを渡す。組み立て（app/services）が値を入れる。入れないとき（テストなど）は本物。 */
export const IdentityContext = createContext<{ readonly identity: IdentityClient; readonly session: SessionGuard }>({
  identity: realIdentity,
  session: realSession,
});

/** 本人とログインのポートを取り出す。 */
export function useIdentity() {
  return useContext(IdentityContext);
}
