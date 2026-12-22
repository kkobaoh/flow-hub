import { type ReactNode, useState } from 'react';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { Choice, darkButton, field, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField, th } from '../shared/components/forms';
import { byIdNumber } from '../shared/utils/listing';
import { permissionLabels, type Permission, type Permissions } from '../features/auth/permissions';
import { dateTimeOf } from '../shared/utils/dateTime';
import {
  durationLabel,
  durationUnitLabel,
  type PermissionChange,
  roleChangeBlockedReason,
  roleDeleteBlockedReason,
  roleProblem,
  stateLabel,
  userAdminBlockedReason,
  userProblem,
  type Duration,
  type DurationUnit,
  type Role,
  type RoleDraft,
  type UserAccount,
} from '../features/user-management/users';

export interface UsersPageProps {
  readonly users: readonly UserAccount[];
  readonly roles: readonly Role[];
  readonly permissions: Permissions;
  readonly onChangeRole: (user: string, role: string) => void;
  readonly onUnlock: (user: string) => void;
  /** 仮のパスワードにする。システムが作ったパスワードを返す（画面で一度だけ見せる）。 */
  readonly onResetPassword: (user: string) => Promise<string>;
  /** ユーザーを加える（デフォルトのロールを付ける）。システムが作った仮のパスワードを返す。 */
  readonly onAddUser: (user: string) => Promise<string>;
  /** ロールを保存する。original は直すロールの id（加えるときは null）。 */
  readonly onSaveRole: (original: string | null, role: { readonly name: string; readonly timeout: Duration; readonly permissions?: readonly Permission[] }) => void | Promise<void>;
  readonly onDeleteRole: (id: string) => void;
  readonly onMakeDefault: (id: string) => void;
  /** 管理者のロールを除く、ロールごとのパーミッション。 */
  readonly onSavePermissions: (permissions: ReadonlyMap<string, ReadonlySet<Permission>>) => void;
}

type Dialog =
  | { readonly kind: 'addUser' }
  | { readonly kind: 'reset'; readonly user: string }
  | { readonly kind: 'password'; readonly user: string; readonly password: string }
  | { readonly kind: 'failed'; readonly message: string }
  // 変えるロールは ID（となくなったときの知らせに使う、開いたときの名前）だけ持ち、描くたびと送るときに今の一覧から引き直す
  | { readonly kind: 'role'; readonly target: { readonly id: string; readonly name: string } | null }
  | { readonly kind: 'deleteRole'; readonly target: Role };


/** ユーザーとロールの管理（docs/screens.md の「9 ユーザーとロールの管理」）。 */
type DirectoryProps = Pick<UsersPageProps, 'users' | 'roles'> & {
  readonly currentUserId?: string;
  readonly readOnly: true;
  readonly onAddUser?: UsersPageProps['onAddUser'] | undefined;
  readonly onChangeRole?: UsersPageProps['onChangeRole'] | undefined;
  readonly onUnlock?: UsersPageProps['onUnlock'] | undefined;
  readonly onMakeDefault?: UsersPageProps['onMakeDefault'] | undefined;
  readonly onDeleteRole?: UsersPageProps['onDeleteRole'] | undefined;
  readonly onSaveRole?: UsersPageProps['onSaveRole'] | undefined;
  readonly onSavePermissionChanges?: ((changes: readonly PermissionChange[]) => Promise<void> | void) | undefined;
  readonly onResetPassword?: UsersPageProps['onResetPassword'] | undefined;
  readonly onIssuedClosed?: () => void;
  /** 操作の記録（管理者だけ）。渡さなければ、タブを出さない。 */
  readonly operationLog?: ReactNode;
};

export function UsersPage(props: UsersPageProps | DirectoryProps) {
  const { users, roles } = props;
  const actions = 'readOnly' in props ? undefined : props;
  const operationLog = 'readOnly' in props ? props.operationLog : undefined;
  const [tab, setTab] = useState<'users' | 'roles' | 'operations'>('users');
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [issuing, setIssuing] = useState(false);
  const blocked = actions ? userAdminBlockedReason(actions.permissions) : props.onAddUser
    ? 'ユーザーの追加、ロールの付け替え、ロックの解除ができます。' : 'ユーザーとロールの変更には管理者ロールが必要です。';
  const allowed = blocked === null;
  const deleteRole = !actions || allowed ? props.onDeleteRole : undefined;
  const saveRole = !actions || allowed ? props.onSaveRole : undefined;
  const savePermissions = 'readOnly' in props ? props.onSavePermissionChanges : allowed ? (changes: readonly PermissionChange[]) => {
    const draft = new Map(roles.filter(role => !role.fixed).map(role => [role.id, new Set(role.permissions)]));
    for (const change of changes) {
      const permissions = draft.get(change.roleId)!;
      if (change.enabled) permissions.add(change.permission);
      else permissions.delete(change.permission);
    }
    props.onSavePermissions(draft);
  } : undefined;
  const add = !actions || allowed ? props.onAddUser : undefined;
  const resetPassword = !actions || allowed ? props.onResetPassword : undefined;
  const close = () => {
    if ('readOnly' in props && (dialog?.kind === 'password' || dialog?.kind === 'failed')) props.onIssuedClosed?.();
    setDialog(null);
  };
  // 確かめているあいだも、ユーザーとロールは今の一覧から引き直す（開いた時点の写しで送らない）。なくなっていたら閉じて知らせる
  const [notice, setNotice] = useState<string | null>(null);
  const resetting = dialog?.kind === 'reset' ? (users.find((u) => u.id === dialog.user) ?? null) : null;
  const deletingRole = dialog?.kind === 'deleteRole' ? (roles.find((r) => r.id === dialog.target.id) ?? null) : null;
  if (dialog?.kind === 'reset' && resetting === null) {
    setDialog(null);
    setNotice(`${dialog.user} は、もう一覧にありません。仮のパスワードにしませんでした。`);
  }
  if (dialog?.kind === 'deleteRole' && deletingRole === null) {
    setDialog(null);
    setNotice(`${dialog.target.name} は、もうありません（ほかの画面で消されたかもしれません）。消しませんでした。`);
  }
  const editingRole = dialog?.kind === 'role' && dialog.target !== null ? (roles.find((r) => r.id === dialog.target?.id) ?? null) : null;
  if (dialog?.kind === 'role' && dialog.target !== null && editingRole === null) {
    setDialog(null);
    setNotice(`${dialog.target.name} は、もうありません（ほかの画面で消されたかもしれません）。変えませんでした。`);
  }
  const noAdmin = blocked ?? 'ユーザーとロールの変更には管理者ロールが必要です。';
  const resetBlocked = !resetPassword ? noAdmin : issuing ? '仮のパスワードを作っています。' : null;
  const deleteRoleBlocked = deletingRole === null ? null : !deleteRole ? noAdmin : roleDeleteBlockedReason(deletingRole, users);
  const defaultRole = roles.find((r) => r.isDefault);
  const showPassword = async (user: string, made: Promise<string>) => {
    setIssuing(true);
    try {
      setDialog({ kind: 'password', user, password: await made });
    } catch (error) {
      setDialog({ kind: 'failed', message: error instanceof Error ? error.message : '仮のパスワードを取得できませんでした。' });
    } finally {
      setIssuing(false);
    }
  };

  return (
    <>
      {blocked !== null && <p className="m-0 text-sm font-bold">{blocked}</p>}
      {notice !== null && (
        <p role="status" className="m-0 text-sm font-bold text-attention">
          {notice}
        </p>
      )}
      <div role="tablist" aria-label="管理するもの" className="flex flex-wrap gap-1 border-b-2 border-line">
        {(
          [
            ['users', 'ユーザー'],
            ['roles', 'ロール'],
            ...(operationLog ? [['operations', '操作の記録'] as const] : []),
          ] as const
        ).map(([key, label]) => (
          <button
            key={key}
            type="button"
            role="tab"
            aria-selected={tab === key}
            onClick={() => setTab(key)}
            className={`-mb-0.5 min-h-12 border-b-3 px-4.5 text-[15px] font-bold focus-visible:outline-3 focus-visible:outline-focus ${tab === key ? 'border-graphite text-graphite' : 'border-transparent text-ink-muted'}`}
          >
            {label}
          </button>
        ))}
      </div>

      {tab === 'operations' && operationLog ? (
        operationLog
      ) : tab !== 'roles' ? (
        <section aria-label="ユーザー" className={section}>
          <div className="flex flex-wrap items-center justify-between gap-3">
            <p className="m-0 max-w-[70ch] text-sm text-ink-muted">
              新しいユーザーには、デフォルトのロール（{defaultRole?.name ?? '－'}）を付けます。パスワードを忘れた人には、仮のパスワードを設定します（次のログインで変更を求めます）。
            </p>
            <button type="button" disabled={!add || issuing} onClick={() => setDialog({ kind: 'addUser' })} className={plainButton}>
              ユーザーを加える
            </button>
          </div>
          <div className="relative overflow-x-auto">
            <table className="w-full min-w-[860px] border-collapse text-sm">
              <thead>
                <tr>
                  {['ユーザー ID', 'ロール', '最後のログイン', '状態'].map((h) => (
                    <th key={h} scope="col" className={th}>
                      {h}
                    </th>
                  ))}
                  <th scope="col" className={th}>
                    <span className="sr-only">操作</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {[...users]
                  .sort((a, b) => byIdNumber(a.id, b.id))
                  .map((u) => {
                    const rolePermissions = actions?.permissions ?? roles.find(r => r.fixed)?.permissions;
                    const reason = props.onChangeRole && rolePermissions
                      ? roleChangeBlockedReason(u, users, roles, rolePermissions) : blocked;
                    return (
                      <tr key={u.id} className="border-b border-disabled-border">
                        <td className={`${td} font-number text-[17px] font-bold`}>{u.id}</td>
                        <td className={td}>
                          <select
                            aria-label={`${u.id} のロール`}
                            value={u.role}
                            disabled={reason !== null}
                            onChange={(e) => props.onChangeRole?.(u.id, e.target.value)}
                            className={`${field} disabled:bg-ground`}
                          >
                            {roles.map((r) => (
                              <option key={r.id} value={r.id}>
                                {r.name}
                              </option>
                            ))}
                          </select>
                          {reason !== null && (allowed || props.onChangeRole) && <p className={`${note} mt-1`}>{reason}</p>}
                        </td>
                        <td className={`${td} font-number text-base font-medium`}>{u.lastLogin === null ? '－' : dateTimeOf(u.lastLogin)}</td>
                        <td className={`${td} font-bold ${u.state.kind === 'active' ? 'text-running' : 'text-attention'}`}>{stateLabel(u.state)}</td>
                        <td className="px-3 py-1.5">
                          <RowActions reason={null}>
                            {u.state.kind === 'locked' && (
                              <button type="button" disabled={!props.onUnlock || (!!actions && !allowed)} onClick={() => props.onUnlock?.(u.id)} className={darkButton}>
                                ロックを外す
                              </button>
                            )}
                            <button type="button" disabled={!resetPassword || issuing || ('currentUserId' in props && props.currentUserId === u.id)} onClick={() => setDialog({ kind: 'reset', user: u.id })} className={plainButton}>
                              仮のパスワードにする
                            </button>
                          </RowActions>
                        </td>
                      </tr>
                    );
                  })}
              </tbody>
            </table>
          </div>
        </section>
      ) : (
        <>
          <section aria-label="ロール" className={section}>
            <div className="flex flex-wrap items-center justify-between gap-3">
              <p className="m-0 max-w-[70ch] text-sm text-ink-muted">
                管理者のロールは、名前とパーミッションが固定で、消せません。デフォルトのロールは消せません（中身は変えられます）。
              </p>
              <button type="button" disabled={!saveRole} onClick={() => setDialog({ kind: 'role', target: null })} className={plainButton}>
                ロールを加える
              </button>
            </div>
            <div className="relative overflow-x-auto">
              <table className="w-full min-w-[860px] border-collapse text-sm">
                <thead>
                  <tr>
                    {['ロール', 'ユーザーの数', '操作がないままログインしておける時間', '印'].map((h) => (
                      <th key={h} scope="col" className={th}>
                        {h}
                      </th>
                    ))}
                    <th scope="col" className={th}>
                      <span className="sr-only">操作</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {roles.map((r) => {
                    const reason = roleDeleteBlockedReason(r, users);
                    return (
                      <tr key={r.id} className="border-b border-disabled-border">
                        <td className={`${td} font-bold`}>{r.name}</td>
                        <td className={`${td} font-number text-[17px] font-semibold`}>{users.filter((u) => u.role === r.id).length}</td>
                        <td className={td}>{durationLabel(r.timeout)}</td>
                        <td className={td}>{[r.isDefault ? 'デフォルト' : '', r.fixed ? '固定' : ''].filter((m) => m !== '').join('、')}</td>
                        <td className="px-3 py-1.5">
                          <RowActions reason={deleteRole && !r.fixed && !r.isDefault ? reason : null}>
                            {!r.isDefault && !r.fixed && (
                              <button type="button" disabled={!props.onMakeDefault || (!!actions && !allowed)} onClick={() => props.onMakeDefault?.(r.id)} className={plainButton}>
                                デフォルトにする
                              </button>
                            )}
                            <button type="button" disabled={!saveRole} onClick={() => setDialog({ kind: 'role', target: r })} className={plainButton}>
                              変える
                            </button>
                            <button type="button" disabled={!deleteRole || reason !== null} onClick={() => setDialog({ kind: 'deleteRole', target: r })} className={plainButton}>
                              消す
                            </button>
                          </RowActions>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          </section>
          <PermissionMatrix roles={roles} allowed={!!savePermissions} onSave={savePermissions} />
        </>
      )}

      {add && dialog?.kind === 'addUser' && (
        <AddUserDialog
          existing={users.map((u) => u.id)}
          defaultRole={defaultRole?.name ?? '－'}
          onSave={(id) => {
            close();
            void showPassword(id, add(id));
          }}
          onCancel={close}
        />
      )}
      {resetting !== null && (
        <ConfirmDialog
          title={`${resetting.id} を仮のパスワードにしますか？`}
          body="現在のパスワードは使えなくなり、すべての端末で再ログインが必要になります。新しい仮パスワードは一度だけ表示します。ログインの失敗回数とロックは引き継ぎます。"
          confirmLabel="仮のパスワードにする"
          tone="danger"
          blocked={resetBlocked}
          onConfirm={() => {
            if (resetBlocked !== null || !resetPassword) return;
            const user = resetting.id;
            close();
            void showPassword(user, resetPassword(user));
          }}
          onCancel={close}
        />
      )}
      {dialog?.kind === 'password' && (
        <FormDialog title={`${dialog.user} の仮のパスワード`} onCancel={close}>
          <p className={note}>この画面を閉じると、もう見られません。本人に伝えてください。次のログインで、パスワードの変更を求めます。</p>
          <p className="m-0 rounded-lg border border-control-border bg-white px-4 py-3 text-center font-number text-[24px] font-bold tracking-wider select-all">{dialog.password}</p>
          <div className="flex justify-end">
            <button type="button" onClick={close} className={darkButton}>
              閉じる
            </button>
          </div>
        </FormDialog>
      )}
      {dialog?.kind === 'failed' && (
        <FormDialog title="仮のパスワードを作れませんでした" onCancel={close}>
          <p className="m-0 text-[15px]">{dialog.message}</p>
          <div className="flex justify-end">
            <button type="button" onClick={close} className={plainButton}>
              閉じる
            </button>
          </div>
        </FormDialog>
      )}
      {dialog?.kind === 'role' && (dialog.target === null || editingRole !== null) && (
        <RoleDialog
          target={editingRole}
          roles={roles}
          onSave={(role) => saveRole?.(editingRole?.id ?? null, role)}
          onCancel={close}
        />
      )}
      {deletingRole !== null && (
        <ConfirmDialog
          title={`${deletingRole.name} を消しますか？`}
          body="このロールを消します。消したロールは、元に戻せません。"
          confirmLabel="ロールを消す"
          tone="danger"
          blocked={deleteRoleBlocked}
          onConfirm={() => {
            if (deleteRoleBlocked !== null) return;
            deleteRole?.(deletingRole.id);
            close();
          }}
          onCancel={close}
        />
      )}
    </>
  );
}

function PermissionMatrix({
  roles,
  allowed,
  onSave,
}: {
  readonly roles: readonly Role[];
  readonly allowed: boolean;
  readonly onSave: DirectoryProps['onSavePermissionChanges'];
}) {
  const [changes, setChanges] = useState<readonly PermissionChange[]>([]);
  const [saving, setSaving] = useState(false);
  const has = (role: Role, permission: Permission) =>
    changes.find(c => c.roleId === role.id && c.permission === permission)?.enabled ?? role.permissions.has(permission);
  function toggle(role: Role, permission: Permission, enabled: boolean) {
    setChanges(previous => {
      const other = previous.filter(c => c.roleId !== role.id || c.permission !== permission);
      return enabled === role.permissions.has(permission) ? other : [...other, { roleId: role.id, permission, enabled }];
    });
  }
  async function save() {
    setSaving(true);
    try {
      await onSave?.(changes);
      setChanges([]);
    } finally {
      setSaving(false);
    }
  }

  return (
    <section aria-labelledby="perm-title" className={section}>
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id="perm-title" className="m-0 text-lg font-bold">
          ロールごとのパーミッション
        </h2>
        <button type="button" disabled={!allowed || saving || changes.length === 0} onClick={save} className={darkButton}>
          パーミッションを保存する
        </button>
      </div>
      <div className="relative overflow-x-auto">
        <table className="w-full min-w-[760px] border-collapse text-sm">
          <thead>
            <tr>
              <th scope="col" className={th}>
                パーミッション
              </th>
              {roles.map((r) => (
                <th key={r.id} scope="col" className={`${th} text-center`}>
                  {r.name}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {permissionLabels.map(([p, label]) => (
              <tr key={p} className="border-b border-disabled-border">
                <th scope="row" className="px-3 py-2 text-left font-normal">
                  {label}
                </th>
                {roles.map((r) => (
                  <td key={r.id} className="px-3 py-2 text-center">
                    <input
                      type="checkbox"
                      checked={has(r, p)}
                      disabled={!allowed || saving || r.fixed || p === 'userAdmin'}
                      onChange={event => toggle(r, p, event.target.checked)}
                      aria-label={`${r.name}：${label}`}
                      className="size-5 accent-graphite"
                    />
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}

function AddUserDialog({ existing, defaultRole, onSave, onCancel }: { readonly existing: readonly string[]; readonly defaultRole: string; readonly onSave: (id: string) => void; readonly onCancel: () => void }) {
  const [id, setId] = useState('');
  return (
    <FormDialog title="ユーザーを加える" onCancel={onCancel}>
      <p className={note}>デフォルトのロール（{defaultRole}）を付けます。仮のパスワードはシステムが作り、加えたあとに一度だけ見せます。</p>
      <TextField label="ユーザー ID" value={id} onChange={setId} />
      <FormFooter problem={userProblem(id, existing)} saveLabel="ユーザーを加える" onCancel={onCancel} onSave={() => onSave(id.trim())} />
    </FormDialog>
  );
}

function RoleDialog({
  target,
  roles,
  onSave,
  onCancel,
}: {
  readonly target: Role | null;
  readonly roles: readonly Role[];
  readonly onSave: (role: { readonly name: string; readonly timeout: Duration; readonly permissions?: readonly Permission[] }) => void | Promise<void>;
  readonly onCancel: () => void;
}) {
  const [selected, setSelected] = useState<readonly Permission[]>([]);
  const [draft, setDraft] = useState<RoleDraft>(
    target === null ? { name: '', amount: '8', unit: 'hours' } : { name: target.name, amount: String(target.timeout.amount), unit: target.timeout.unit },
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  async function submit() {
    setBusy(true);
    setError('');
    try {
      await onSave({ name: draft.name.trim(), timeout: { amount: Number(draft.amount), unit: draft.unit }, ...(target === null && { permissions: selected }) });
      onCancel();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '保存結果を確認できませんでした。');
    } finally {
      setBusy(false);
    }
  }
  const cancel = () => { if (!busy) onCancel(); };
  const problem = roleProblem(draft, roles, target?.id ?? null);
  return (
    <FormDialog title={target === null ? 'ロールを加える' : `${target.name} を変える`} onCancel={cancel}>
      {target?.fixed !== true && <TextField label="ロールの名前" value={draft.name} onChange={(name) => setDraft((d) => ({ ...d, name }))} />}
      <div className="flex items-end gap-2">
        <div className="flex-1">
          <TextField label="ログインしておける時間" numeric value={draft.amount} onChange={(amount) => setDraft((d) => ({ ...d, amount }))} />
        </div>
        <Choice
          label="単位"
          unselected={false}
          value={draft.unit}
          options={(Object.keys(durationUnitLabel) as DurationUnit[]).map((u) => [u, durationUnitLabel[u]] as const)}
          onChange={(unit) => setDraft((d) => ({ ...d, unit: unit as DurationUnit }))}
        />
      </div>
      {target === null && <fieldset disabled={busy} className="grid gap-2">
        <legend>付与するパーミッション</legend>
        {permissionLabels.filter(([key]) => key !== 'userAdmin').map(([key, label]) => (
          <label key={key} className="flex gap-2">
            <input type="checkbox" aria-label={label} checked={selected.includes(key)} onChange={event => {
              const checked = event.currentTarget.checked;
              setSelected(previous => checked ? [...previous, key] : previous.filter(value => value !== key));
            }} />{label}
          </label>
        ))}
      </fieldset>}
      {error && <p role="alert">{error}</p>}
      <FormFooter problem={busy ? '保存中です。' : problem} saveLabel="ロールを保存する" onCancel={cancel} onSave={submit} />
    </FormDialog>
  );
}
