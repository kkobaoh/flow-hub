import { say } from '../../shared/i18n/language';
import { useState, type ReactNode } from 'react';
import { noReplyText } from '../../shared/api/postCommand';
import { darkButton, FormDialog, note, plainButton } from '../../shared/components/forms';
import { errorText } from '../../shared/utils/errorText';

type Issued = { readonly kind: 'password'; readonly user: string; readonly password: string } | { readonly kind: 'failed'; readonly message: string };

/**
 * 仮のパスワードを作り、できたら一度だけ見せる。
 * 作っているあいだにタブを移っても失わないように、ユーザーの欄ではなく、画面（UsersPage）が持つ。
 */
export function useIssuedPassword(onClosed: (() => void) | undefined): {
  readonly issuing: boolean;
  /** made は、作ったパスワードを返す操作（もう送ったもの）。 */
  readonly show: (user: string, made: Promise<string>) => void;
  readonly dialog: ReactNode;
} {
  const [issuing, setIssuing] = useState(false);
  const [issued, setIssued] = useState<Issued | null>(null);
  const wait = async (user: string, made: Promise<string>) => {
    setIssuing(true);
    try {
      setIssued({ kind: 'password', user, password: await made });
    } catch (error) {
      setIssued({ kind: 'failed', message: errorText(error, noReplyText()) });
    } finally {
      setIssuing(false);
    }
  };
  const close = () => {
    onClosed?.();
    setIssued(null);
  };
  const dialog = (
    <>
      {issued?.kind === 'password' && (
        <FormDialog title={say({ ja: `${issued.user} の仮のパスワード`, en: `Temporary password for ${issued.user}` })} onCancel={close}>
          <p className={note}>{say({ ja: 'この画面を閉じると、もう見られません。本人に伝えてください。次のログインで、パスワードの変更を求めます。', en: 'It cannot be shown again after you close this screen. Give it to the user. They will be asked to change it at the next login.' })}</p>
          <p className="m-0 rounded-lg border border-control-border bg-white px-4 py-3 text-center font-number text-[24px] font-bold tracking-wider select-all">{issued.password}</p>
          <div className="flex justify-end">
            <button type="button" onClick={close} className={darkButton}>
              {say({ ja: '閉じる', en: 'Close' })}
            </button>
          </div>
        </FormDialog>
      )}
      {issued?.kind === 'failed' && (
        <FormDialog title={say({ ja: '仮のパスワードを作れませんでした', en: 'The temporary password could not be created' })} onCancel={close}>
          <p className="m-0 text-[15px]">{issued.message}</p>
          <div className="flex justify-end">
            <button type="button" onClick={close} className={plainButton}>
              {say({ ja: '閉じる', en: 'Close' })}
            </button>
          </div>
        </FormDialog>
      )}
    </>
  );
  return { issuing, show: (user, made) => void wait(user, made), dialog };
}
