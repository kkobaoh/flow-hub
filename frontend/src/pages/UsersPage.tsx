import { Tabs } from '../shared/components/Tabs';
import { BlockedNote, Notice } from '../shared/components/Notice';
import { DataTable } from '../shared/components/DataTable';
import { noReplyText } from '../shared/api/postCommand';
import { errorText } from '../shared/utils/errorText';
import { needsPermission, WAITING_TEXT } from '../shared/utils/sendBlocked';
import { type ReactNode, useState } from 'react';
import { ConfirmDialog } from '../shared/components/ConfirmDialog';
import { Choice, darkButton, field, FormDialog, FormFooter, note, plainButton, RowActions, section, td, TextField, th } from '../shared/components/forms';
import { sortById } from '../shared/utils/listing';
import { permissionLabels, type Permission } from '../features/auth/permissions';
import { dateTimeOf } from '../shared/utils/dateTime';
import {
  durationLabel,
  durationUnitLabel,
  type PermissionChange,
  roleChangeBlockedReason,
  roleDeleteBlockedReason,
  roleProblem,
  stateLabel,
  userProblem,
  type Duration,
  type DurationUnit,
  type Role,
  type RoleDraft,
  type UserAccount,
} from '../features/user-management/users';
import { useEditing } from '../shared/utils/editing';
import { useOpenTarget } from '../shared/utils/useOpenTarget';

/** 渡されていない操作は、押せなくする（管理者のロールだけに渡す）。 */
export interface UsersPageProps {
  readonly users: readonly UserAccount[];
  readonly roles: readonly Role[];
  /** 今ログインしている人（自分のパスワードは、仮のパスワードにできない）。 */
  readonly currentUserId?: string;
  readonly onChangeRole?: ((user: string, role: string) => void) | undefined;
  readonly onUnlock?: ((user: string) => void) | undefined;
  /** 仮のパスワードにする。システムが作ったパスワードを返す（画面で一度だけ見せる）。 */
  readonly onResetPassword?: ((user: string) => Promise<string>) | undefined;
  /** ユーザーを加える（デフォルトのロールを付ける）。システムが作った仮のパスワードを返す。 */
  readonly onAddUser?: ((user: string) => Promise<string>) | undefined;
  /** 仮のパスワードを見せる画面を閉じた。 */
  readonly onIssuedClosed?: () => void;
  /** ロールを保存する。original は直すロールの id（加えるときは null）。 */
  readonly onSaveRole?:
    | ((original: string | null, role: { readonly name: string; readonly timeout: Duration; readonly permissions?: readonly Permission[] }) => void | Promise<void>)
    | undefined;
  readonly onDeleteRole?: ((id: string) => void) | undefined;
  readonly onMakeDefault?: ((id: string) => void) | undefined;
  /** 変えたパーミッションだけを保存する。返すのは、入れた変更を片付けてよいか（受け付けられたか、すべて取り消した。断られたわけは、渡す側が画面の上に出す）。 */
  readonly onSavePermissionChanges?: ((changes: readonly PermissionChange[]) => Promise<boolean>) | undefined;
  /** 今はサーバーへ送れないわけ（つながっていない、送っている途中）。送れるなら null。 */
  readonly blocked: string | null;
  /** 操作の記録（管理者だけ）。渡さなければ、タブを出さない。 */
  readonly operationLog?: ReactNode;
}

type Dialog =
  | { readonly kind: 'addUser' }
  | { readonly kind: 'password'; readonly user: string; readonly password: string }
  | { readonly kind: 'failed'; readonly message: string }
  | { readonly kind: 'addRole' };

/** 変える・消すロール。名前は、なくなったときの知らせに使う（開いたときの名前）。 */
type RoleRef = { readonly id: string; readonly name: string };


/** ユーザーとロールの管理（docs/screens.md の「9 ユーザーとロールの管理」）。 */
export function UsersPage(props: UsersPageProps) {
  const { users, roles, onAddUser, onResetPassword, onDeleteRole, onSaveRole, operationLog } = props;
  const [tab, setTab] = useState<'users' | 'roles' | 'operations'>('users');
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [issuing, setIssuing] = useState(false);
  const close = () => setDialog(null);
  const closeIssued = () => {
    props.onIssuedClosed?.();
    close();
  };
  const [notice, setNotice] = useState<string | null>(null);
  const [resetting, setResetting] = useOpenTarget(
    (id: string) => users.find((u) => u.id === id),
    (id) => setNotice(`${id} は、もう一覧にありません。仮のパスワードにしませんでした。`),
  );
  const roleOf = (role: RoleRef) => roles.find((r) => r.id === role.id);
  const [editingRole, setEditingRole] = useOpenTarget(roleOf, ({ name }) => setNotice(`${name} は、もうありません（ほかの画面で消されたかもしれません）。変えませんでした。`));
  const [deletingRole, setDeletingRole] = useOpenTarget(roleOf, ({ name }) => setNotice(`${name} は、もうありません（ほかの画面で消されたかもしれません）。消しませんでした。`));
  const noAdmin = needsPermission('ユーザーとロールの変更');
  // つながっていない・送っている途中・仮のパスワードを作っている途中は、どの操作も押せない
  const sendBlocked = props.blocked ?? (issuing ? '仮のパスワードを作っています。' : null);
  const locked = sendBlocked !== null;
  const resetBlocked = onResetPassword ? sendBlocked : noAdmin;
  const deleteRoleBlocked = deletingRole === null ? null : !onDeleteRole ? noAdmin : (roleDeleteBlockedReason(deletingRole.target, users) ?? sendBlocked);
  const defaultRole = roles.find((r) => r.isDefault);
  const showPassword = async (user: string, made: Promise<string>) => {
    setIssuing(true);
    try {
      setDialog({ kind: 'password', user, password: await made });
    } catch (error) {
      setDialog({ kind: 'failed', message: errorText(error, noReplyText()) });
    } finally {
      setIssuing(false);
    }
  };

  return (
    <>
      <p className="m-0 text-sm font-bold">{onAddUser ? 'ユーザーの追加、ロールの付け替え、ロックの解除ができます。' : noAdmin}</p>
      <BlockedNote text={props.blocked} />
      <Notice text={notice} role="status" />
      <Tabs
        label="管理するもの"
        tabs={[['users', 'ユーザー'], ['roles', 'ロール'], ...(operationLog ? [['operations', '操作の記録'] as const] : [])] as const}
        current={tab}
        onSelect={setTab}
      />

      {tab === 'operations' && operationLog ? (
        operationLog
      ) : tab !== 'roles' ? (
        <section aria-label="ユーザー" className={section}>
          <div className="flex flex-wrap items-center justify-between gap-3">
            <p className="m-0 max-w-[70ch] text-sm text-ink-muted">
              新しいユーザーには、デフォルトのロール（{defaultRole?.name ?? '－'}）を付けます。パスワードを忘れた人には、仮のパスワードを設定します（次のログインで変更を求めます）。
            </p>
            <button type="button" disabled={!onAddUser || locked} onClick={() => setDialog({ kind: 'addUser' })} className={plainButton}>
              ユーザーを加える
            </button>
          </div>
          <DataTable columns={['ユーザー ID', 'ロール', '最後のログイン', '状態']} buttons="操作" minWidth="min-w-[860px]">
            {sortById(users).map((u) => {
                const reason = props.onChangeRole ? roleChangeBlockedReason(u, users, roles) : noAdmin;
                return (
                  <tr key={u.id} className="border-b border-disabled-border">
                    <td className={`${td} font-number text-[17px] font-bold`}>{u.id}</td>
                    <td className={td}>
                      <select
                        aria-label={`${u.id} のロール`}
                        value={u.role}
                        disabled={reason !== null || locked}
                        onChange={(e) => props.onChangeRole?.(u.id, e.target.value)}
                        className={`${field} disabled:bg-ground`}
                      >
                        {roles.map((r) => (
                          <option key={r.id} value={r.id}>
                            {r.name}
                          </option>
                        ))}
                      </select>
                      {reason !== null && props.onChangeRole && <p className={`${note} mt-1`}>{reason}</p>}
                    </td>
                    <td className={`${td} font-number text-base font-medium`}>{u.lastLogin === null ? '－' : dateTimeOf(u.lastLogin)}</td>
                    <td className={`${td} font-bold ${u.state.kind === 'active' ? 'text-running' : 'text-attention'}`}>{stateLabel(u.state)}</td>
                    <td className="px-3 py-1.5">
                      <RowActions reason={null}>
                        {u.state.kind === 'locked' && (
                          <button type="button" disabled={!props.onUnlock || locked} onClick={() => props.onUnlock?.(u.id)} className={darkButton}>
                            ロックを外す
                          </button>
                        )}
                        <button type="button" disabled={!onResetPassword || locked || props.currentUserId === u.id} onClick={() => setResetting(u.id)} className={plainButton}>
                          仮のパスワードにする
                        </button>
                      </RowActions>
                    </td>
                  </tr>
                );
              })}
          </DataTable>
        </section>
      ) : (
        <>
          <section aria-label="ロール" className={section}>
            <div className="flex flex-wrap items-center justify-between gap-3">
              <p className="m-0 max-w-[70ch] text-sm text-ink-muted">
                管理者のロールは、名前とパーミッションが固定で、消せません。デフォルトのロールは消せません（中身は変えられます）。
              </p>
              <button type="button" disabled={!onSaveRole || locked} onClick={() => setDialog({ kind: 'addRole' })} className={plainButton}>
                ロールを加える
              </button>
            </div>
            <DataTable columns={['ロール', 'ユーザーの数', '操作がないままログインしておける時間', '印']} buttons="操作" minWidth="min-w-[860px]">
              {roles.map((r) => {
                const reason = roleDeleteBlockedReason(r, users);
                return (
                  <tr key={r.id} className="border-b border-disabled-border">
                    <td className={`${td} font-bold`}>{r.name}</td>
                    <td className={`${td} font-number text-[17px] font-semibold`}>{users.filter((u) => u.role === r.id).length}</td>
                    <td className={td}>{durationLabel(r.timeout)}</td>
                    <td className={td}>{[r.isDefault ? 'デフォルト' : '', r.fixed ? '固定' : ''].filter((m) => m !== '').join('、')}</td>
                    <td className="px-3 py-1.5">
                      <RowActions reason={onDeleteRole && !r.fixed && !r.isDefault ? reason : null}>
                        {!r.isDefault && !r.fixed && (
                          <button type="button" disabled={!props.onMakeDefault || locked} onClick={() => props.onMakeDefault?.(r.id)} className={plainButton}>
                            デフォルトにする
                          </button>
                        )}
                        <button type="button" disabled={!onSaveRole || locked} onClick={() => setEditingRole(r)} className={plainButton}>
                          変える
                        </button>
                        <button type="button" disabled={!onDeleteRole || reason !== null || locked} onClick={() => setDeletingRole(r)} className={plainButton}>
                          消す
                        </button>
                      </RowActions>
                    </td>
                  </tr>
                );
              })}
            </DataTable>
          </section>
          <PermissionMatrix locked={locked} roles={roles} onSave={props.onSavePermissionChanges} />
        </>
      )}

      {onAddUser && dialog?.kind === 'addUser' && (
        <AddUserDialog
          existing={users.map((u) => u.id)}
          defaultRole={defaultRole?.name ?? '－'}
          onSave={(id) => {
            close();
            void showPassword(id, onAddUser(id));
          }}
          onCancel={close}
          blocked={sendBlocked}
        />
      )}
      {resetting !== null && (
        <ConfirmDialog
          title={`${resetting.key} を仮のパスワードにしますか？`}
          body="現在のパスワードは使えなくなり、すべての端末で再ログインが必要になります。新しい仮パスワードは一度だけ表示します。ログインの失敗回数とロックは引き継ぎます。"
          confirmLabel="仮のパスワードにする"
          tone="danger"
          blocked={resetBlocked}
          onConfirm={() => {
            setResetting(null);
            if (onResetPassword) void showPassword(resetting.key, onResetPassword(resetting.key));
          }}
          onCancel={() => setResetting(null)}
        />
      )}
      {dialog?.kind === 'password' && (
        <FormDialog title={`${dialog.user} の仮のパスワード`} onCancel={closeIssued}>
          <p className={note}>この画面を閉じると、もう見られません。本人に伝えてください。次のログインで、パスワードの変更を求めます。</p>
          <p className="m-0 rounded-lg border border-control-border bg-white px-4 py-3 text-center font-number text-[24px] font-bold tracking-wider select-all">{dialog.password}</p>
          <div className="flex justify-end">
            <button type="button" onClick={closeIssued} className={darkButton}>
              閉じる
            </button>
          </div>
        </FormDialog>
      )}
      {dialog?.kind === 'failed' && (
        <FormDialog title="仮のパスワードを作れませんでした" onCancel={closeIssued}>
          <p className="m-0 text-[15px]">{dialog.message}</p>
          <div className="flex justify-end">
            <button type="button" onClick={closeIssued} className={plainButton}>
              閉じる
            </button>
          </div>
        </FormDialog>
      )}
      {(dialog?.kind === 'addRole' || editingRole !== null) && (
        <RoleDialog
          target={editingRole?.target ?? null}
          roles={roles}
          onSave={(role) => onSaveRole?.(editingRole?.key.id ?? null, role)}
          onCancel={() => {
            close();
            setEditingRole(null);
          }}
          blocked={onSaveRole ? sendBlocked : noAdmin}
        />
      )}
      {deletingRole !== null && (
        <ConfirmDialog
          title={`${deletingRole.target.name} を消しますか？`}
          body="このロールを消します。消したロールは、元に戻せません。"
          confirmLabel="ロールを消す"
          tone="danger"
          blocked={deleteRoleBlocked}
          onConfirm={() => {
            onDeleteRole?.(deletingRole.key.id);
            setDeletingRole(null);
          }}
          onCancel={() => setDeletingRole(null)}
        />
      )}
    </>
  );
}

function PermissionMatrix({
  locked,
  roles,
  onSave,
}: {
  /** 今は送れない（保存を押せなくする。入れた変更は残す）。 */
  readonly locked: boolean;
  readonly roles: readonly Role[];
  readonly onSave: UsersPageProps['onSavePermissionChanges'];
}) {
  const allowed = onSave !== undefined;
  const [entered, setChanges] = useState<readonly PermissionChange[]>([]);
  // 入れた変更のうち、今の一覧と違うものだけ（読み直した一覧で、もう同じになったもの、ロールごとなくなったものは送らない）
  const changes = entered.filter((c) => roles.some((r) => r.id === c.roleId && r.permissions.has(c.permission) !== c.enabled));
  useEditing(changes.length > 0);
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
      // 応答がない・権限がないなどで断られたら、入れた変更は残す（直すか、もう一度送れるように）
      if (await onSave?.(changes)) {
        setChanges([]);
      }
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
        <button type="button" disabled={!allowed || saving || locked || changes.length === 0} onClick={save} className={darkButton}>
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

function AddUserDialog({
  existing,
  defaultRole,
  onSave,
  onCancel,
  blocked,
}: {
  readonly existing: readonly string[];
  readonly defaultRole: string;
  readonly onSave: (id: string) => void;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
}) {
  const [id, setId] = useState('');
  return (
    <FormDialog title="ユーザーを加える" onCancel={onCancel}>
      <p className={note}>デフォルトのロール（{defaultRole}）を付けます。仮のパスワードはシステムが作り、加えたあとに一度だけ見せます。</p>
      <TextField label="ユーザー ID" value={id} onChange={setId} />
      <FormFooter blocked={blocked} problem={userProblem(id, existing)} saveLabel="ユーザーを加える" onCancel={onCancel} onSave={() => onSave(id.trim())} />
    </FormDialog>
  );
}

function RoleDialog({
  target,
  roles,
  onSave,
  onCancel,
  blocked,
}: {
  readonly target: Role | null;
  readonly roles: readonly Role[];
  readonly onSave: (role: { readonly name: string; readonly timeout: Duration; readonly permissions?: readonly Permission[] }) => void | Promise<void>;
  readonly onCancel: () => void;
  /** 今は送れないわけ（送れるなら null）。 */
  readonly blocked: string | null;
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
      setError(errorText(reason, noReplyText()));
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
      <Notice text={error} />
      <FormFooter blocked={blocked ?? (busy ? WAITING_TEXT : null)} problem={problem} saveLabel="ロールを保存する" onCancel={cancel} onSave={submit} />
    </FormDialog>
  );
}
