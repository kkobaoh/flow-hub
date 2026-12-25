import { say } from '../../shared/i18n/language';
import { useRef, useState } from 'react';
import { useIdentity } from '../../features/auth/identity';
import { errorText } from '../../shared/utils/errorText';

/** ログアウトする。できなければ、わけを error に出す。送っているあいだに重ねて押しても、1回だけ送る。 */
export function useLogout() {
  const { identity, session } = useIdentity();
  const loggingOut = useRef(false);
  const [error, setError] = useState('');
  const logout = async () => {
    if (loggingOut.current) return;
    loggingOut.current = true;
    setError('');
    try {
      await identity.logout();
      session.end();
    } catch (reason) {
      setError(errorText(reason, say({ ja: 'サーバーに接続できませんでした。', en: 'Could not connect to the server.' })));
    } finally {
      loggingOut.current = false;
    }
  };
  return { logout, error };
}
