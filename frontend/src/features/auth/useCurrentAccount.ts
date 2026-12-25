import { useCallback, useEffect, useRef, useState } from 'react';
import { useIdentity } from './identity';
import type { Language } from '../../shared/i18n/language';
import type { Permissions } from './permissions';
import { showTimesIn } from '../../shared/utils/dateTime';

export interface Account {
  readonly userId: string;
  readonly roleName: string;
  readonly permissions: Permissions;
  /** 本人が選んだ、画面の言語。まだ選んでいなければ undefined。 */
  readonly language?: Language | undefined;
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
          showTimesIn(data.timeZone);
          const account = { ...data, permissions: new Set(data.permissions) };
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
