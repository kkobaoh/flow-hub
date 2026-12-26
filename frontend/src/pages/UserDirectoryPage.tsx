import { say } from '../shared/i18n/language';
import { Notice } from '../shared/components/Notice';
import { useEffect, useState } from 'react';
import { DirectoryAccessError, PermissionChangesCanceledError, type UserDirectory } from '../features/user-management/api/userDirectory';
import { useIdentity, type UserDirectoryClient } from '../features/auth/identity';
import { noReplyText } from '../shared/api/postCommand';
import { errorText } from '../shared/utils/errorText';
import { offlineText, sendBlockedReason } from '../shared/utils/sendBlocked';
import { useCommand } from '../shared/utils/useCommand';
import { plainButton } from '../shared/components/forms';
import { OperationLogPanel } from './OperationLogPanel';
import { UsersPage } from './UsersPage';

type View = { kind: 'loading' | 'login' | 'failed' } | { kind: 'ready'; data: UserDirectory };

/** 利用者とロールの管理。読み書きは、注入した利用者とロールの管理のポートを通す（load を渡せば、読むのだけ差し替える）。 */
export function UserDirectoryPage({
  load: loadOverride,
  canManage = true,
  offline,
}: {
  readonly load?: UserDirectoryClient['load'];
  readonly canManage?: boolean;
  /** サーバーとつながっていない（操作を送れない）。 */
  readonly offline: boolean;
}) {
  const { directory } = useIdentity().identity;
  const load = loadOverride ?? directory.load;
  const { savePermissions, saveRole, addUser, changeUserRole, deleteRole, resetUserPassword, setDefaultRole, unlockUser } = directory;
  const [view, setView] = useState<View>({ kind: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const { sending, notice, send } = useCommand();
  /** 送って、断られたら理由を出し、どちらでも一覧を読み直す。 */
  const update = (operation: () => Promise<void>) =>
    send(async () => {
      try {
        await operation();
        return null;
      } catch (error) {
        return errorText(error, noReplyText());
      } finally {
        setAttempt(n => n + 1);
      }
    });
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
    case 'loading': return <p>{say({ ja: 'ユーザーとロールを読み込んでいます。', en: 'Loading users and roles.' })}</p>;
    case 'login': return <p>{say({ ja: '一覧を見るには通常ログインが必要です。', en: 'Log in with a normal account to see the list.' })}<a className="underline" href="/login">{say({ ja: 'ログイン画面へ', en: 'Go to the login screen' })}</a></p>;
    case 'failed': return <div role="alert"><p>{say({ ja: 'ユーザーとロールを読み込めませんでした。', en: 'Users and roles could not be loaded.' })}</p>
      <button className={plainButton} onClick={() => { setView({ kind: 'loading' }); setAttempt(n => n + 1); }}>{say({ ja: '読み直す', en: 'Reload' })}</button></div>;
    case 'ready': return <><Notice text={notice} /><UsersPage {...view.data}
      blocked={sendBlockedReason(null, offline ? offlineText(say({ ja: 'ユーザーとロールを変えられません', en: 'users and roles cannot be changed' })) : null, sending)}
      operationLog={canManage && view.data.canAddUser ? <OperationLogPanel load={directory.loadOperations} /> : undefined}
      onSaveRole={editable ? async (id, role) => {
        await saveRole(id, role);
        setAttempt(n => n + 1);
      } : undefined}
      onSavePermissionChanges={editable ? async changes => {
        let canceled = false;
        const saved = await update(() => savePermissions(changes).catch((error: unknown) => {
          canceled = error instanceof PermissionChangesCanceledError;
          throw error;
        }));
        return saved || canceled;
      } : undefined}
      onResetPassword={editable ? resetUserPassword : undefined}
      onMakeDefault={editable ? role => void update(() => setDefaultRole(role)) : undefined}
      onDeleteRole={editable ? role => void update(() => deleteRole(role)) : undefined}
      onChangeRole={editable ? (user, role) => void update(() => changeUserRole(user, role)) : undefined}
      onUnlock={editable ? user => {
        const state = view.data.users.find(account => account.id === user)?.state;
        const lockToken = state?.kind === 'locked' ? state.lockToken : undefined;
        if (lockToken) void update(() => unlockUser(user, lockToken));
      } : undefined}
      onAddUser={editable ? addUser : undefined} onIssuedClosed={() => setAttempt(n => n + 1)} /></>;
  }
}
