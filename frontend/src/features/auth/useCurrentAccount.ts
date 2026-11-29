import { useCallback, useEffect, useRef, useState } from 'react';
import { screenFetch, watchDeniedOperation } from '../../shared/api/screenSession';
import type { Permission, Permissions } from './permissions';

export interface Account {
  readonly userId: string;
  readonly roleName: string;
  readonly permissions: Permissions;
}

type State = { kind: 'loading' | 'failed' } | { kind: 'ready'; account: Account };

export function useCurrentAccount(screen: string, target: string | null, connection: string, fixture?: Account) {
  const [state, setState] = useState<State>({ kind: 'loading' });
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
  useEffect(() => watchDeniedOperation(refresh), [refresh]);
  useEffect(() => {
    if (fixture) return;
    const controller = new AbortController();
    async function load() {
      setState({ kind: 'loading' });
      try {
        const response = await screenFetch('/identity/user/account', { signal: controller.signal, cache: 'no-store' });
        if (!response.ok) throw new Error('本人情報を取得できませんでした。');
        const data: { userId: string; roleName: string; permissions: Permission[] } = await response.json();
        if (!controller.signal.aborted) setState({ kind: 'ready', account: { ...data, permissions: new Set(data.permissions) } });
      } catch {
        if (!controller.signal.aborted) setState({ kind: 'failed' });
      }
    }
    void load();
    return () => controller.abort();
  }, [screen, target, attempt, fixture]);
  return { account: fixture ?? (state.kind === 'ready' ? state.account : null), failed: !fixture && state.kind === 'failed', refresh };
}
