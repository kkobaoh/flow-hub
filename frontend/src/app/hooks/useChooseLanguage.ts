import { useRef, useState } from 'react';
import { useIdentity } from '../../features/auth/identity';
import type { Language } from '../../shared/i18n/language';
import { errorText } from '../../shared/utils/errorText';

/**
 * 画面の言語を選ぶ。サーバーに残してから、本人情報を読み直す（refresh。画面は、読み直した本人情報の言語で作り直す）。
 * 残せなければ、わけを error に出し、言語は変えない。送っているあいだに重ねて押しても、1回だけ送る。
 */
export function useChooseLanguage(refresh: () => void) {
  const { identity } = useIdentity();
  const sending = useRef(false);
  const [error, setError] = useState('');
  const choose = async (language: Language) => {
    if (sending.current) return;
    sending.current = true;
    setError('');
    try {
      await identity.chooseLanguage(language);
      refresh();
    } catch (reason) {
      setError(errorText(reason, ''));
    } finally {
      sending.current = false;
    }
  };
  return { choose, error };
}
