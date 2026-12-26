import { say } from '../shared/i18n/language';
import { errorText } from '../shared/utils/errorText';
import { useEffect, useState } from 'react';
import { changeOwnPassword, SessionExpired, userLogin, type LoginSession } from '../features/auth/api/userLogin';
import { darkButton, field, section } from '../shared/components/forms';

export function UserLoginPage({ api = userLogin, changeOwn = false }: { readonly api?: typeof userLogin; readonly changeOwn?: boolean }) {
  const [session, setSession] = useState<LoginSession | null>();
  const [id, setId] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [current, setCurrent] = useState('');
  const [changed, setChanged] = useState(false);
  const changing = changeOwn && !changed && session && !session.mustChangePassword;
  useEffect(() => {
    let active = true;
    api.session().then(value => { if (active) setSession(value); })
      .catch(() => { if (active) { setError(say({ ja: 'ログイン状態を確認できませんでした。', en: 'Your login status could not be confirmed.' })); setSession(null); } });
    return () => { active = false; };
  }, [api]);

  async function submit() {
    if (busy || session === undefined) return;
    setBusy(true);
    setError('');
    try {
      if (!session) await api.login(id, password);
      else if (session.mustChangePassword) await api.update(password, session.requestToken);
      else if (changing) {
        await changeOwnPassword(current, password, session.requestToken);
        setCurrent('');
        setChanged(true);
      } else {
        await api.logout(session.requestToken);
        setChanged(false);
      }
      setPassword('');
      setSession(await api.session());
    } catch (e) {
      if (e instanceof SessionExpired) { setSession(null); setPassword(''); setCurrent(''); }
      setError(errorText(e, say({ ja: 'サーバーに接続できませんでした。', en: 'Could not connect to the server.' })));
    } finally {
      setBusy(false);
    }
  }

  const ready = session && !session.mustChangePassword;
  return (
    <main className="mx-auto max-w-lg px-4 py-12 text-graphite">
      <section className={section}>
        <h1 className="text-xl font-bold">{changing ? say({ ja: '自分のパスワードを変える', en: 'Change your password' }) : session?.mustChangePassword ? say({ ja: '初回パスワード変更', en: 'First password change' }) : say({ ja: 'ログイン', en: 'Log in' })}</h1>
        {session === undefined ? <p>{say({ ja: 'ログイン状態を確認しています。', en: 'Checking your login status.' })}</p> : (
          <form className="flex flex-col gap-3" onSubmit={event => { event.preventDefault(); void submit(); }}>
            {session ? <p>{say({ ja: `ユーザー ID　${session.userId}`, en: `User ID  ${session.userId}` })}</p> : (
              <label className="flex flex-col gap-1">{say({ ja: 'ユーザー ID', en: 'User ID' })}
                <input className={field} autoComplete="username" disabled={busy} value={id} onChange={e => setId(e.target.value)} />
              </label>
            )}
            {changing && <label className="flex flex-col gap-1">{say({ ja: '現在のパスワード', en: 'Current password' })}
              <input type="password" className={field} autoComplete="current-password" disabled={busy} value={current} onChange={e => setCurrent(e.target.value)} />
            </label>}
            {changed && <p role="status">{say({ ja: 'パスワードを変更しました。', en: 'Your password was changed.' })}</p>}
            {ready && !changing ? <a href="/" className="underline">{say({ ja: '全体の様子を開く', en: 'Open the overview' })}</a> : (
              <label className="flex flex-col gap-1">{session ? say({ ja: '新しいパスワード', en: 'New password' }) : say({ ja: 'パスワード', en: 'Password' })}
                <input type="password" className={field} value={password} disabled={busy}
                  autoComplete={session ? 'new-password' : 'current-password'} onChange={e => setPassword(e.target.value)} />
              </label>
            )}
            {session?.mustChangePassword && <p>{say({ ja: `仮パスワードと異なる、${session.minimumLength}文字以上のパスワードを入力してください。`, en: `Enter a password of at least ${session.minimumLength} characters, different from the temporary one.` })}</p>}
            {changing && <p>{say({ ja: `現在と異なる、${session.minimumLength}文字以上のパスワードを入力してください。変更後、ほかの端末では再ログインが必要です。`, en: `Enter a password of at least ${session.minimumLength} characters, different from the current one. You will need to log in again on other devices.` })}</p>}
            {error && <p role="alert">{error}</p>}
            <button className={darkButton} disabled={busy || (!session && !id.trim()) || (!ready && !password) || (!!changing && (!current || !password))}>
              {changing ? say({ ja: '変更する', en: 'Change' }) : ready ? say({ ja: 'ログアウト', en: 'Log out' }) : session ? say({ ja: '変更する', en: 'Change' }) : say({ ja: 'ログイン', en: 'Log in' })}
            </button>
          </form>
        )}
      </section>
    </main>
  );
}
