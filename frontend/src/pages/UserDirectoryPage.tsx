import { useEffect, useState } from 'react';
import { DirectoryAccessError, type UserDirectory } from '../features/user-management/userDirectory';
import { useIdentity, type UserDirectoryClient } from '../features/auth/identity';
import { plainButton } from '../shared/components/forms';
import { OperationLogPanel } from './OperationLogPanel';
import { UsersPage } from './UsersPage';

type View = { kind: 'loading' | 'login' | 'failed' } | { kind: 'ready'; data: UserDirectory };

/** 利用者とロールの管理。読み書きは、注入した利用者とロールの管理のポートを通す（load を渡せば、読むのだけ差し替える）。 */
export function UserDirectoryPage({ load: loadOverride, canManage = true }: { readonly load?: UserDirectoryClient['load']; readonly canManage?: boolean }) {
  const { directory } = useIdentity().identity;
  const load = loadOverride ?? directory.load;
  const { savePermissions, saveRole, addUser, changeUserRole, deleteRole, resetUserPassword, setDefaultRole, unlockUser } = directory;
  const [view, setView] = useState<View>({ kind: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const [errorMessage, setErrorMessage] = useState('');
  async function update(operation: Promise<void>) {
    setErrorMessage('');
    try {
      await operation;
    } catch (error) {
      setErrorMessage(error instanceof Error ? error.message : '変更結果を確認できませんでした。');
    } finally {
      setAttempt(n => n + 1);
    }
  }
  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    load(controller.signal).then(data => {
      if (controller.signal.aborted) return;
      setView({ kind: 'ready', data });
      if (data.refreshAfterMs !== undefined) {
        timer = setTimeout(() => setAttempt(n => n + 1), Math.min(data.refreshAfterMs, 2_147_483_647));
      }
    }).catch((error: unknown) => {
      if (!controller.signal.aborted) setView({ kind: error instanceof DirectoryAccessError ? 'login' : 'failed' });
    });
    return () => { controller.abort(); clearTimeout(timer); };
  }, [load, attempt, canManage]);
  const editable = canManage && view.kind === 'ready' && view.data.canAddUser;
  switch (view.kind) {
    case 'loading': return <p>ユーザーとロールを読み込んでいます。</p>;
    case 'login': return <p>一覧を見るには通常ログインが必要です。<a className="underline" href="/login">ログイン画面へ</a></p>;
    case 'failed': return <div role="alert"><p>ユーザーとロールを読み込めませんでした。</p>
      <button className={plainButton} onClick={() => { setView({ kind: 'loading' }); setAttempt(n => n + 1); }}>読み直す</button></div>;
    case 'ready': return <>{errorMessage && <p role="alert">{errorMessage}</p>}<UsersPage readOnly {...view.data}
      operationLog={canManage && view.data.canAddUser ? <OperationLogPanel load={directory.loadOperations} /> : undefined}
      onSaveRole={editable ? async (id, role) => {
        await saveRole(id, role);
        setAttempt(n => n + 1);
      } : undefined}
      onSavePermissionChanges={editable ? changes => update(savePermissions(changes)) : undefined}
      onResetPassword={editable ? resetUserPassword : undefined}
      onMakeDefault={editable ? role => update(setDefaultRole(role)) : undefined}
      onDeleteRole={editable ? role => update(deleteRole(role)) : undefined}
      onChangeRole={editable ? (user, role) => update(changeUserRole(user, role)) : undefined}
      onUnlock={editable ? user => {
        const state = view.data.users.find(account => account.id === user)?.state;
        if (state?.kind === 'locked' && state.lockToken) void update(unlockUser(user, state.lockToken));
      } : undefined}
      onAddUser={editable ? addUser : undefined} onIssuedClosed={() => setAttempt(n => n + 1)} /></>;
  }
}
