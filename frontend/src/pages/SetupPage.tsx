import { say } from '../shared/i18n/language';
import { errorText } from '../shared/utils/errorText';
import { useState } from 'react';
import { darkButton, field, section } from '../shared/components/forms';
import { FirstAdministratorPage } from './FirstAdministratorPage';
import { loginSetup } from '../features/auth/api/setupRequests';

export function SetupPage({ login = loginSetup }: { readonly login?: (password: string) => Promise<void> }) {
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [authenticated, setAuthenticated] = useState(false);
  const [error, setError] = useState('');
  async function submit() {
    if (busy || !password) return;
    setBusy(true);
    setError('');
    try {
      await login(password);
      setPassword('');
      setAuthenticated(true);
    } catch (e) {
      setError(errorText(e, say({ ja: 'サーバーに接続できませんでした。', en: 'Could not connect to the server.' })));
    } finally {
      setBusy(false);
    }
  }
  if (authenticated) return <FirstAdministratorPage />;
  return (
    <main className="mx-auto max-w-lg px-4 py-12 text-graphite">
      <section className={section}>
        <h1 className="text-xl font-bold">{say({ ja: '初期設定', en: 'Setup' })}</h1>
        <p>{say({ ja: '初期設定専用の setup でログインします。', en: 'Log in with the setup-only account "setup".' })}</p>
        <form className="flex flex-col gap-3" onSubmit={(event) => { event.preventDefault(); void submit(); }}>
          <label className="flex flex-col gap-1">{say({ ja: '設置先のパスワード', en: 'Site password' })}
            <input className={field} type="password" autoComplete="current-password" value={password}
              onChange={(event) => setPassword(event.target.value)} disabled={busy} />
          </label>
          {error && <p role="alert">{error}</p>}
          <button className={darkButton} disabled={!password || busy}>{say({ ja: 'ログイン', en: 'Log in' })}</button>
        </form>
      </section>
    </main>
  );
}
