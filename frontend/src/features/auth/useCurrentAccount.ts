import { useCallback, useEffect, useRef, useState } from 'react';
import { useIdentity } from './identity';
import { setServerTimeZone } from '../../shared/utils/dateTime';
import type { Permissions } from './permissions';

export interface Account {
  readonly userId: string;
  readonly roleName: string;
  readonly permissions: Permissions;
}

type State = { kind: 'loading' | 'failed' } | { kind: 'ready'; account: Account };

export function useCurrentAccount(screen: string, target: string | null, connection: string, fixture?: Account) {
  const [state, setState] = useState<State>({ kind: 'loading' });
  const [lastAccount, setLastAccount] = useState<Account | null>(null);
  const [attempt, setAttempt] = useState(0);
  const refresh = useCallback(() => setAttempt(value => value + 1), []);
  const reconnecting = useRef(false);
  useEffect(() => {
    if (connection === 'reconnecting') reconnecting.current = true;
    if (connection === 'connected' && reconnecting.current) {
      reconnecting.current = false;
      refresh();
    }
  }, [connection, refresh]);
  const { identity, session } = useIdentity();
  useEffect(() => session.watchDenied(refresh), [session, refresh]);
  useEffect(() => {
    if (fixture) return;
    const controller = new AbortController();
    async function load() {
      setState({ kind: 'loading' });
      try {
        const data = await identity.loadAccount(controller.signal);
        if (!controller.signal.aborted) {
          try {
            setServerTimeZone(data.timeZone);
          } catch (error) {
            // このブラウザーが知らない時間帯。時刻の見え方のために、緊急停止などの操作まで止めない（このブラウザーの時刻で出す）
            console.error(`サーバーの時間帯（${data.timeZone}）を、このブラウザーは使えません。`, error);
          }
          const account = { userId: data.userId, roleName: data.roleName, permissions: new Set(data.permissions) };
          setLastAccount(account);
          setState({ kind: 'ready', account });
        }
      } catch {
        if (!controller.signal.aborted) setState({ kind: 'failed' });
      }
    }
    void load();
    return () => controller.abort();
  }, [screen, target, attempt, fixture, identity]);
  return { lastAccount: fixture ?? lastAccount, account: fixture ?? (state.kind === 'ready' ? state.account : null), failed: !fixture && state.kind === 'failed', refresh };
}
