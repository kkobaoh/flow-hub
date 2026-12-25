import { say, sayEach } from '../../../shared/i18n/language';
import { parseAccount } from '../../auth/account';
import { deviceClock, type Clock } from '../../../shared/utils/clock';
import { screenFetch } from '../../../shared/api/screenSession';
import { COMMAND_TIMEOUT_MS, forbiddenText, invalidText, noReplyText, notFoundText, postWithSession, refusalNotice } from '../../../shared/api/postCommand';
import type { Permission } from '../../auth/permissions';
import type { Duration, PermissionChange, Role, UserAccount } from '../users';
import { readResult } from '../../../shared/api/wire';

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
  if (!response.ok) throw new Error(say({ ja: '一覧を取得できませんでした。', en: 'The list could not be loaded.' }));
  return response;
}

function duration(minutes: number): Duration {
  if (minutes % 1440 === 0) return { amount: minutes / 1440, unit: 'days' };
  if (minutes % 60 === 0) return { amount: minutes / 60, unit: 'hours' };
  return { amount: minutes, unit: 'minutes' };
}

/** 利用者とロールの一覧を読む。clock は、サーバーの時刻が応答にないときに使う端末の時計。 */
export async function fetchUserDirectory(signal: AbortSignal, clock: Clock = deviceClock): Promise<UserDirectory> {
  const response = await read('users', signal);
  const serverTime = Date.parse(response.headers.get('Date') ?? '');
  const readAt = performance.now();
  const users: UserWire[] = await response.json();
  const roles: RoleWire[] = await (await read('roles', signal)).json();
  const account = parseAccount(await (await read('account', signal)).json());
  const firstExpiry = users.reduce((first, user) => user.lockedUntil ? Math.min(first, Date.parse(user.lockedUntil)) : first, Infinity);
  const now = Number.isFinite(serverTime) ? serverTime + (performance.now() - readAt) : clock().getTime();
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

/** ほかの操作と同じ送り口で送る（CSRF のトークンを付け、10秒まで待つ。やり直さない）。 */
const postDirectory = (path: string, data: Record<string, string | readonly Permission[]> | readonly PermissionChange[]): Promise<Response> =>
  postWithSession('', `/identity/user/${path}`, COMMAND_TIMEOUT_MS, data);

/**
 * 応答の中身（`{ "result": "…" }`）。サーバーは、成功も業務の断り（重なった名前、知らない相手など）も 200 と result で返す
 * （上位の窓口と同じ形。2026-12-21）。形の誤りは 400、権限は 403 で、中身は読まない（result は空）。
 */
const directoryResult = async (response: Response): ReturnType<typeof readResult> => (response.ok ? readResult(response) : { result: '' });

/** 断りの文（docs/screens.md「断りの文の形」）。モックも同じ文で断る。 */
export const DIRECTORY_REFUSALS = {
  get duplicateRole() { return refusalNotice(say({ ja: 'このロール名は、もう使われています', en: 'That role name is already in use' }), say({ ja: 'ほかの名前を入れてください。', en: 'Enter another name.' })); },
  get roleNotFound() { return notFoundText(say({ ja: 'そのロール', en: 'That role' }), say({ ja: 'ほかの画面で消されたかもしれません。', en: 'It may have been deleted on another screen. ' })); },
  get rolesDeleted() { return refusalNotice(say({ ja: 'そのロールが、もうありません', en: 'That role no longer exists' }), say({ ja: '変更をすべて取り消しました。一覧を確かめてください。', en: 'All changes were canceled. Check the list.' })); },
  get protectedRole() { return refusalNotice(say({ ja: '固定・デフォルト・ユーザーに付けてあるロールは、消せません', en: 'Fixed roles, the default role and roles assigned to users cannot be deleted' })); },
  get lastAdministrator() { return refusalNotice(say({ ja: '最後の管理者のロールは、変えられません', en: 'The role of the last administrator cannot be changed' })); },
  get userNotFound() { return notFoundText(say({ ja: 'そのユーザー', en: 'That user' }), say({ ja: 'ほかの画面で変えられたかもしれません。', en: 'It may have been changed on another screen. ' })); },
  get lockChanged() { return refusalNotice(say({ ja: '表示したあとに、新しいロックがかかりました', en: 'A new lock was set after this was displayed' })); },
  get duplicateUser() { return refusalNotice(say({ ja: 'このユーザー ID は、もう使われています', en: 'That user ID is already in use' }), say({ ja: 'ほかの ID を入れてください。', en: 'Enter another ID.' })); },
} as const;

/**
 * 応答を読む。権限がない（403）・業務の断り（result）は、断りの文の例外にする。知らない result と読めない応答は、届いたかわからないとする。
 * action は「ロールを保存する」などの操作、success は成功の result、refusals は断りの result ごとの文。
 */
async function accepted(response: Response, action: string, success: string, refusals: Readonly<Record<string, string>>): ReturnType<typeof readResult> {
  if (response.status === 403) throw new Error(forbiddenText(action));
  const body = await directoryResult(response);
  if (body.result !== success) throw new Error(refusals[body.result] ?? noReplyText());
  return body;
}

/** ロールの中身が正しくなくて断られた（400）ときの、わけごとの文。 */
const ROLE_PROBLEMS = sayEach({
  invalidPermissions: { ja: '選択したパーミッションを確認してください。', en: 'Check the permissions you selected.' },
  invalidName: { ja: 'ロールの名前を確認してください。', en: 'Check the role name.' },
  invalidTimeout: { ja: '無操作期限を認証で扱える範囲の正の整数で入力してください。', en: 'Enter a positive whole number within the supported range for the time until logout.' },
});

export async function saveRole(id: string | null, role: { name: string; timeout: Duration; permissions?: readonly Permission[] }): Promise<void> {
  const minutes = role.timeout.amount * { days: 1440, hours: 60, minutes: 1 }[role.timeout.unit];
  const response = await postDirectory('roles/save', { ...(id === null ? { permissions: role.permissions ?? [] } : { roleId: id }), name: role.name, minutes: String(minutes) });
  if (response.status === 400) throw new Error(ROLE_PROBLEMS[(await response.json().catch(() => ({}))).reason as keyof typeof ROLE_PROBLEMS] ?? invalidText());
  await accepted(response, say({ ja: 'ロールを保存する', en: 'save roles' }), 'saved', { duplicate: DIRECTORY_REFUSALS.duplicateRole, notFound: DIRECTORY_REFUSALS.roleNotFound });
}

/** 変えようとしたロールが消されていて、パーミッションの変更をすべて取り消した（画面に入れた変更も片付ける）。 */
export class PermissionChangesCanceledError extends Error {}

export async function savePermissions(changes: readonly PermissionChange[]): Promise<void> {
  try {
    await accepted(await postDirectory('roles/permissions', changes), say({ ja: 'パーミッションを保存する', en: 'save permissions' }), 'saved', { notFound: DIRECTORY_REFUSALS.rolesDeleted });
  } catch (error) {
    throw error instanceof Error && error.message === DIRECTORY_REFUSALS.rolesDeleted ? new PermissionChangesCanceledError(error.message) : error;
  }
}

export async function deleteRole(roleId: string): Promise<void> {
  await accepted(await postDirectory('roles/delete', { roleId }), say({ ja: 'ロールを消す', en: 'delete roles' }), 'deleted', { protected: DIRECTORY_REFUSALS.protectedRole });
}

export async function setDefaultRole(roleId: string): Promise<void> {
  await accepted(await postDirectory('roles/default', { roleId }), say({ ja: 'デフォルトのロールを変える', en: 'change the default role' }), 'changed', { notFound: DIRECTORY_REFUSALS.roleNotFound });
}

export async function changeUserRole(userId: string, roleId: string): Promise<void> {
  await accepted(await postDirectory('users/role', { userId, roleId }), say({ ja: 'ユーザーのロールを変える', en: 'change users\' roles' }), 'changed', {
    lastAdministrator: DIRECTORY_REFUSALS.lastAdministrator,
    notFound: DIRECTORY_REFUSALS.userNotFound,
  });
}

export async function unlockUser(userId: string, lockToken: string): Promise<void> {
  await accepted(await postDirectory('users/unlock', { userId, lockToken }), say({ ja: 'ロックを外す', en: 'unlock users' }), 'unlocked', {
    lockChanged: DIRECTORY_REFUSALS.lockChanged,
    notFound: DIRECTORY_REFUSALS.userNotFound,
  });
}

export async function addUser(userId: string): Promise<string> {
  const body = await accepted(await postDirectory('users', { userId }), say({ ja: 'ユーザーを加える', en: 'add users' }), 'created', { duplicate: DIRECTORY_REFUSALS.duplicateUser });
  return String(body.temporaryPassword);
}

export async function resetUserPassword(userId: string): Promise<string> {
  const body = await accepted(await postDirectory('users/temporary-password', { userId }), say({ ja: '仮のパスワードにする', en: 'set temporary passwords' }), 'issued', { notFound: DIRECTORY_REFUSALS.userNotFound });
  return String(body.temporaryPassword);
}
