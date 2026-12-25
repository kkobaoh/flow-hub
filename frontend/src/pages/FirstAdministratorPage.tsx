import { say } from '../shared/i18n/language';
import { errorText } from '../shared/utils/errorText';
import { useState } from 'react';
import { darkButton, field, section } from '../shared/components/forms';
import { userProblem } from '../features/user-management/users';
import { createAdministrator } from '../features/auth/api/setupRequests';

export function FirstAdministratorPage({ create = createAdministrator }: { readonly create?: (id: string) => Promise<string> }) {
  const [id, setId] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState<{ password: string } | 'closed'>();
  const problem = userProblem(id, []);
  async function submit() {
    if (busy || problem || result) return;
    setBusy(true);
    setError('');
    try {
      setResult({ password: await create(id.trim()) });
    } catch (e) {
      setError(errorText(e, say({ ja: 'サーバーに接続できませんでした。', en: 'Could not connect to the server.' })));
    } finally {
      setBusy(false);
    }
  }
  return (
    <main className="mx-auto max-w-lg px-4 py-12 text-graphite">
      <section className={section}>
        <h1 className="text-xl font-bold">{say({ ja: '最初の管理者の作成', en: 'Create the first administrator' })}</h1>
        {result === 'closed' ? <><p>{say({ ja: '初期設定が完了しました。', en: 'Setup is complete.' })}</p><a href="/login" className="underline">{say({ ja: '管理者としてログインする', en: 'Log in as administrator' })}</a></> : result ? (
          <>
            <p>{say({ ja: `${id.trim()} の仮パスワードです。閉じると再表示できません。`, en: `This is the temporary password for ${id.trim()}. It cannot be shown again after you close it.` })}</p>
            <output className="break-all rounded-lg bg-white p-3 font-mono">{result.password}</output>
            <button type="button" className={darkButton} onClick={() => setResult('closed')}>{say({ ja: '閉じる', en: 'Close' })}</button>
          </>
        ) : (
          <form className="flex flex-col gap-3" onSubmit={(event) => { event.preventDefault(); void submit(); }}>
            <label className="flex flex-col gap-1">{say({ ja: '管理者 ID', en: 'Administrator ID' })}
              <input className={field} value={id} onChange={(event) => setId(event.target.value)} disabled={busy} autoComplete="off" />
            </label>
            {id && problem && <p>{problem}</p>}
            {error && <p role="alert">{error}</p>}
            <button className={darkButton} disabled={busy || !!problem}>{say({ ja: '管理者を作成する', en: 'Create administrator' })}</button>
          </form>
        )}
      </section>
    </main>
  );
}
