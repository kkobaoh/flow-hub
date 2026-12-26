import { type Language } from '../../../shared/i18n/language';
import type { Permission } from '../../../features/auth/permissions';
import type { Role, UserAccount } from '../../../features/user-management/users';
import { DIRECTORY_REFUSALS } from '../../../features/user-management/api/userDirectory';
import { demoRoles, demoUsers } from '../../demo/demo';
import type { IdentityClient } from '../../../features/auth/identity';

/** モックで動かすときの、ログインしている人（管理者）。 */
export const MOCK_USER = 'admin01';

/** モックで出す仮のパスワード。 */
export const MOCK_TEMPORARY_PASSWORD = 'mock-temp-0000';

/**
 * モックの本人とログインのポート。利用者とロールを画面の中だけで持ち、読み込み直すと元に戻る。
 * 断るときは、本物と同じ文の例外にする。
 */
export function createMockIdentity(): IdentityClient {
  let roles: Role[] = demoRoles.map((r) => ({ ...r, permissions: new Set(r.permissions) }));
  let users: UserAccount[] = [...demoUsers];
  let language: Language | undefined;
  const role = (id: string) => roles.find((r) => r.id === id);
  const replaceRole = (id: string, patch: Partial<Role>) => {
    roles = roles.map((r) => (r.id === id ? { ...r, ...patch } : r));
  };
  const myRole = () => role(users.find((u) => u.id === MOCK_USER)?.role ?? 'admin');

  return {
    loadAccount() {
      const mine = myRole();
      return Promise.resolve({ userId: MOCK_USER, roleName: mine?.name ?? '管理者', permissions: [...(mine?.permissions ?? [])], timeZone: null, language });
    },
    chooseLanguage(chosen) {
      language = chosen;
      return Promise.resolve();
    },
    directory: {
      loadOperations() {
        return Promise.resolve({ entries: [], hasMore: false }); // モックのサーバーは、操作を記録しない
      },
      load() {
        return Promise.resolve({ currentUserId: MOCK_USER, canAddUser: myRole()?.permissions.has('userAdmin') ?? false, users: [...users], roles: [...roles] });
      },
      saveRole(id, input) {
        if (roles.some((r) => r.name === input.name && r.id !== id)) {
          return Promise.reject(new Error(DIRECTORY_REFUSALS.duplicateRole));
        }
        if (id === null) {
          roles = [...roles, { id: `role-${roles.length + 1}`, name: input.name, timeout: input.timeout, permissions: new Set<Permission>(input.permissions ?? []), isDefault: false, fixed: false }];
        } else if (role(id) === undefined) {
          return Promise.reject(new Error(DIRECTORY_REFUSALS.roleNotFound));
        } else {
          replaceRole(id, { name: input.name, timeout: input.timeout });
        }
        return Promise.resolve();
      },
      savePermissions(changes) {
        for (const change of changes) {
          const target = role(change.roleId);
          if (target === undefined) {
            return Promise.reject(new Error(DIRECTORY_REFUSALS.rolesDeleted));
          }
          const next = new Set(target.permissions);
          if (change.enabled) {
            next.add(change.permission);
          } else {
            next.delete(change.permission);
          }
          replaceRole(change.roleId, { permissions: next });
        }
        return Promise.resolve();
      },
      deleteRole(roleId) {
        const target = role(roleId);
        if (target === undefined || target.fixed || target.isDefault || users.some((u) => u.role === roleId)) {
          return Promise.reject(new Error(DIRECTORY_REFUSALS.protectedRole));
        }
        roles = roles.filter((r) => r.id !== roleId);
        return Promise.resolve();
      },
      setDefaultRole(roleId) {
        if (role(roleId) === undefined) {
          return Promise.reject(new Error(DIRECTORY_REFUSALS.roleNotFound));
        }
        roles = roles.map((r) => ({ ...r, isDefault: r.id === roleId }));
        return Promise.resolve();
      },
      changeUserRole(userId, roleId) {
        const admins = users.filter((u) => role(u.role)?.fixed === true);
        if (admins.length === 1 && admins[0]!.id === userId && role(roleId)?.fixed !== true) {
          return Promise.reject(new Error(DIRECTORY_REFUSALS.lastAdministrator));
        }
        users = users.map((u) => (u.id === userId ? { ...u, role: roleId } : u));
        return Promise.resolve();
      },
      unlockUser(userId) {
        users = users.map((u) => (u.id === userId ? { ...u, state: { kind: 'active' } } : u));
        return Promise.resolve();
      },
      addUser(userId) {
        if (users.some((u) => u.id === userId)) {
          return Promise.reject(new Error(DIRECTORY_REFUSALS.duplicateUser));
        }
        const defaultRole = roles.find((r) => r.isDefault)?.id ?? 'viewer';
        users = [...users, { id: userId, role: defaultRole, lastLogin: null, state: { kind: 'mustChangePassword' } }];
        return Promise.resolve(MOCK_TEMPORARY_PASSWORD);
      },
      resetUserPassword(userId) {
        users = users.map((u) => (u.id === userId ? { ...u, state: { kind: 'mustChangePassword' } } : u));
        return Promise.resolve(MOCK_TEMPORARY_PASSWORD);
      },
    },
    logout: () => Promise.resolve(),
  };
}
