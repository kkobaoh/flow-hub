import { screenFetch } from '../../shared/api/screenSession';
import type { Permission } from '../auth/permissions';
import type { Duration, PermissionChange, Role, UserAccount } from './users';

export interface UserDirectory {
  readonly currentUserId: string;
  readonly users: readonly UserAccount[];
  readonly roles: readonly Role[];
  readonly refreshAfterMs?: number;
  readonly canAddUser: boolean;
}

interface RoleWire {
  id: string;
  name: string;
  fixed: boolean;
  isDefault: boolean;
  idleTimeoutMinutes: number;
  permissions: Permission[];
}

interface UserWire {
  id: string;
  role: string;
  lastLogin: string | null;
  mustChangePassword: boolean;
  lockedUntil: string | null;
  lockToken: string | null;
}

export class DirectoryAccessError extends Error {}

async function read(name: string, signal: AbortSignal): Promise<Response> {
  const response = await screenFetch('/identity/user/' + name, { signal, cache: 'no-store' });
  if (response.status === 401 || response.status === 403) throw new DirectoryAccessError();
  if (!response.ok) throw new Error('一覧を取得できませんでした。');
  return response;
}

function duration(minutes: number): Duration {
  if (minutes % 1440 === 0) return { amount: minutes / 1440, unit: 'days' };
  if (minutes % 60 === 0) return { amount: minutes / 60, unit: 'hours' };
  return { amount: minutes, unit: 'minutes' };
}

export async function fetchUserDirectory(signal: AbortSignal): Promise<UserDirectory> {
  const response = await read('users', signal);
  const serverTime = Date.parse(response.headers.get('Date') ?? '');
  const readAt = performance.now();
  const users: UserWire[] = await response.json();
  const roles: RoleWire[] = await (await read('roles', signal)).json();
  const account: { userId: string; permissions: Permission[] } = await (await read('account', signal)).json();
  const firstExpiry = users.reduce((first, user) => user.lockedUntil ? Math.min(first, Date.parse(user.lockedUntil)) : first, Infinity);
  const now = Number.isFinite(serverTime) ? serverTime + (performance.now() - readAt) : Date.now();
  return {
    currentUserId: account.userId,
    canAddUser: account.permissions.includes('userAdmin'),
    ...(Number.isFinite(firstExpiry) && { refreshAfterMs: Math.max(1, firstExpiry - now) }),
    users: users.map(user => ({
      id: user.id, role: user.role, lastLogin: user.lastLogin ? new Date(user.lastLogin) : null,
      state: user.lockedUntil ? { kind: 'locked', until: new Date(user.lockedUntil), ...(user.lockToken && { lockToken: user.lockToken }) }
        : { kind: user.mustChangePassword ? 'mustChangePassword' : 'active' },
    })),
    roles: roles.map(role => ({
      id: role.id, name: role.name, fixed: role.fixed, isDefault: role.isDefault,
      timeout: duration(role.idleTimeoutMinutes), permissions: new Set(role.permissions),
    })),
  };
}

async function postDirectory(path: string, data: Record<string, string | readonly Permission[]> | readonly PermissionChange[]): Promise<Response> {
  const form = await screenFetch('/identity/user/session', { cache: 'no-store' });
  if (!form.ok) throw new Error('ログイン状態を確認してください。');
  const { requestToken } = await form.json();
  return screenFetch('/identity/user/' + path, {
    method: 'POST', cache: 'no-store',
    headers: { 'Content-Type': 'application/json', 'X-FlowHub-CSRF': requestToken },
    body: JSON.stringify(data),
  });
}

/**
 * 応答の中身（`{ "result": "…" }`）。サーバーは、成功も業務の断り（重なった名前、知らない相手など）も 200 と result で返す
 * （上位の窓口と同じ形。2026-12-21）。形の誤りは 400、権限は 403。読めなければ result は空。
 */
async function directoryResult(response: Response): Promise<{ readonly result: string; readonly temporaryPassword?: unknown }> {
  if (!response.ok) return { result: '' };
  const body: unknown = await response.json().catch(() => null);
  const result = (body as { result?: unknown } | null)?.result;
  return { ...(body as object), result: typeof result === 'string' ? result : '' };
}

const USER_NOT_FOUND = '対象のユーザーが見つかりません。一覧を確認してください。';

/** 断りの result を文にする（知らない result と、読めない応答は unknown の文）。成功の result なら何もしない。 */
function throwUnless(result: string, success: string, refusals: Readonly<Record<string, string>>, unknown: string): void {
  if (result === success) return;
  throw new Error(refusals[result] ?? unknown);
}

export async function saveRole(id: string | null, role: { name: string; timeout: Duration; permissions?: readonly Permission[] }): Promise<void> {
  const minutes = role.timeout.amount * { days: 1440, hours: 60, minutes: 1 }[role.timeout.unit];
  const response = await postDirectory('roles/save', { ...(id === null ? { permissions: role.permissions ?? [] } : { roleId: id }), name: role.name, minutes: String(minutes) });
  if (response.status === 400) throw new Error(await response.json().catch(() => '入力内容とログイン状態を確認してください。'));
  if (response.status === 403) throw new Error('ロールの保存には管理者権限が必要です。');
  throwUnless((await directoryResult(response)).result, 'saved',
    { duplicate: 'このロール名はすでに使われています。', notFound: '対象のロールが見つかりません。' }, 'ロールの保存結果を確認できませんでした。');
}

export async function savePermissions(changes: readonly PermissionChange[]): Promise<void> {
  const response = await postDirectory('roles/permissions', changes);
  if (response.status === 403) throw new Error('パーミッションの保存には管理者権限が必要です。');
  throwUnless((await directoryResult(response)).result, 'saved',
    { notFound: '対象のロールが削除されたため、変更をすべて取り消しました。一覧を読み直します。' }, 'パーミッションの保存結果を確認できませんでした。一覧を読み直します。');
}

export async function deleteRole(roleId: string): Promise<void> {
  const response = await postDirectory('roles/delete', { roleId });
  if (response.status === 403) throw new Error('ロールの削除には管理者権限が必要です。');
  throwUnless((await directoryResult(response)).result, 'deleted',
    { protected: '固定・デフォルト・ユーザーに割り当て済みのロールは削除できません。一覧を確認してください。' }, 'ロールの削除結果を確認できませんでした。');
}

export async function setDefaultRole(roleId: string): Promise<void> {
  const response = await postDirectory('roles/default', { roleId });
  if (response.status === 403) throw new Error('デフォルトロールの変更には管理者権限が必要です。');
  throwUnless((await directoryResult(response)).result, 'changed',
    { notFound: '指定したロールが見つかりません。一覧を確認してください。' }, 'デフォルトロールの変更結果を確認できませんでした。');
}

export async function changeUserRole(userId: string, roleId: string): Promise<void> {
  const response = await postDirectory('users/role', { userId, roleId });
  if (response.status === 403) throw new Error('ロールの変更には管理者権限が必要です。');
  throwUnless((await directoryResult(response)).result, 'changed',
    { lastAdministrator: '最後の管理者のロールは変更できません。', notFound: USER_NOT_FOUND }, 'ロールの変更結果を確認できませんでした。一覧を確認してください。');
}

export async function unlockUser(userId: string, lockToken: string): Promise<void> {
  const response = await postDirectory('users/unlock', { userId, lockToken });
  if (response.status === 403) throw new Error('ロックの解除には管理者権限が必要です。');
  throwUnless((await directoryResult(response)).result, 'unlocked',
    { lockChanged: '表示後に新しいロックがかかりました。一覧を確認してください。', notFound: USER_NOT_FOUND }, 'ロックの解除結果を確認できませんでした。');
}

export async function addUser(userId: string): Promise<string> {
  const response = await postDirectory('users', { userId });
  if (response.status === 403) throw new Error('ユーザーを加えるには管理者ロールが必要です。');
  const body = await directoryResult(response);
  throwUnless(body.result, 'created', { duplicate: 'このユーザー ID はすでに登録されています。' }, 'ユーザーの追加結果を確認できませんでした。一覧を確認してください。');
  return String(body.temporaryPassword);
}

export async function resetUserPassword(userId: string): Promise<string> {
  const response = await postDirectory('users/temporary-password', { userId });
  if (response.status === 403) throw new Error('このユーザーの仮パスワードを再発行する権限がありません。');
  const body = await directoryResult(response);
  throwUnless(body.result, 'issued', { notFound: USER_NOT_FOUND }, '仮パスワードの再発行結果を確認できませんでした。');
  return String(body.temporaryPassword);
}
