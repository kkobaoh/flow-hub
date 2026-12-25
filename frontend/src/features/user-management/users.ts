import { say, sayEach } from '../../shared/i18n/language';
import type { Permission, Permissions } from '../auth/permissions';
import { dateTimeOf } from '../../shared/utils/dateTime';
import { isPositiveWholeNumber } from '../../shared/utils/numberInput';
import { needsPermission } from '../../shared/utils/sendBlocked';

export type DurationUnit = 'minutes' | 'hours' | 'days';

export interface PermissionChange {
  readonly roleId: string;
  readonly permission: Permission;
  readonly enabled: boolean;
}

export const durationUnitLabel: Record<DurationUnit, string> = sayEach({ minutes: { ja: '分', en: 'minutes' }, hours: { ja: '時間', en: 'hours' }, days: { ja: '日', en: 'days' } });

/** 操作がないままログインしておける時間。 */
export interface Duration {
  readonly amount: number;
  readonly unit: DurationUnit;
}

/** ロール。id は変わらない（名前は変えられる）。fixed は管理者のロール（名前とパーミッションを変えられず、消せない）。 */
export interface Role {
  readonly id: string;
  readonly name: string;
  readonly permissions: Permissions;
  readonly timeout: Duration;
  readonly isDefault: boolean;
  readonly fixed: boolean;
}

export type UserState = { readonly kind: 'active' } | { readonly kind: 'locked'; readonly until: Date; readonly lockToken?: string } | { readonly kind: 'mustChangePassword' };

export interface UserAccount {
  readonly id: string;
  /** ロールの id。 */
  readonly role: string;
  readonly lastLogin: Date | null;
  readonly state: UserState;
}

export interface RoleDraft {
  readonly name: string;
  readonly amount: string;
  readonly unit: DurationUnit;
}

/** ユーザーのロールを付け替えられない理由。最後の管理者は付け替えられない。 */
export function roleChangeBlockedReason(user: UserAccount, users: readonly UserAccount[], roles: readonly Role[]): string | null {
  const admin = roles.find((r) => r.fixed);
  if (admin !== undefined && user.role === admin.id && users.filter((u) => u.role === admin.id).length <= 1) {
    return say({ ja: '最後の管理者なので、ロールを付け替えられません。', en: 'This is the last administrator, so the role cannot be changed.' });
  }
  return null;
}

/** ロールを消せない理由。管理者のロール、デフォルトのロール、ユーザーに付けてあるロールは消せない。 */
export function roleDeleteBlockedReason(role: Role, users: readonly UserAccount[]): string | null {
  if (role.fixed) {
    return say({ ja: '管理者のロールは消せません。', en: 'The administrator role cannot be deleted.' });
  }
  if (role.isDefault) {
    return say({ ja: 'デフォルトのロールは消せません。', en: 'The default role cannot be deleted.' });
  }
  const count = users.filter((u) => u.role === role.id).length;
  return count === 0 ? null : say({ ja: `${count}人のユーザーに付けてあるので、消せません。先にロールを付け替えてください。`, en: `It is assigned to ${count} users, so it cannot be deleted. Change their roles first.` });
}

export function userProblem(id: string, existing: readonly string[]): string | null {
  const i = id.trim();
  if (i === '') {
    return say({ ja: 'ユーザー ID を入れてください。', en: 'Enter a user ID.' });
  }
  if (i === 'setup') {
    return say({ ja: 'setup は初期設定専用のユーザー ID です。', en: '"setup" is a user ID reserved for setup.' });
  }
  return existing.includes(i) ? say({ ja: `${i} は、もう使っています。`, en: `${i} is already in use.` }) : null;
}

/** ロールを保存できない理由。original は直すロールの id（加えるときは null）。 */
export function roleProblem(draft: RoleDraft, roles: readonly Role[], original: string | null): string | null {
  const name = draft.name.trim();
  if (name === '') {
    return say({ ja: 'ロールの名前を入れてください。', en: 'Enter the role name.' });
  }
  if (roles.some((r) => r.name === name && r.id !== original)) {
    return say({ ja: `${name} は、もう使っています。`, en: `${name} is already in use.` });
  }
  if (!isPositiveWholeNumber(draft.amount)) {
    return say({ ja: 'ログインしておける時間を、1 以上の整数で入れてください。', en: 'Enter a whole number of 1 or more for the time until logout.' });
  }
  return null;
}

export function durationLabel(d: Duration): string {
  return `${d.amount}${durationUnitLabel[d.unit]}`;
}

export function stateLabel(state: UserState): string {
  switch (state.kind) {
    case 'active':
      return say({ ja: '使える', en: 'Active' });
    case 'locked':
      return say({ ja: `ロック中（ログインの失敗が続いたため。${dateTimeOf(state.until)} まで）`, en: `Locked (repeated failed logins; until ${dateTimeOf(state.until)})` });
    case 'mustChangePassword':
      return say({ ja: '仮のパスワード（次のログインで変更を求める）', en: 'Temporary password (must be changed at the next login)' });
  }
}

/** 管理者のロールがなくて、変えられないわけ。 */
export const noAdmin = () => needsPermission(say({ ja: 'ユーザーとロールの変更', en: 'Changing users and roles' }));
