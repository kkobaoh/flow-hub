import { say, listSeparator } from '../../shared/i18n/language';
import type { SnapshotKind } from '../realtime/link';
import { SNAPSHOT_KINDS } from '../realtime/snapshotKinds';

export interface StaleNoticeProps {
  /** 形が正しくなくて使えず、最新ではない様子の種類。 */
  readonly kinds: readonly SnapshotKind[];
}

/**
 * サーバーから届いた様子を使えなかったときに、上の帯のすぐ下に出す知らせ（docs/screens.md「どの画面にも出すもの」。基本の原則2・5）。
 * 前の様子のまま出しているので、いまの様子だと思わないように伝える。どれもなければ何も出さない。
 */
export function StaleNotice({ kinds }: StaleNoticeProps) {
  if (kinds.length === 0) {
    return null;
  }
  const unread = kinds.map((k) => say(SNAPSHOT_KINDS[k].label)).join(listSeparator());
  return (
    <p role="alert" className="m-0 bg-attention px-3 py-2 text-center text-sm font-bold text-white sm:px-5">
      {say({ ja: `${unread} の様子を読めなかったので、表示は最新ではありません。読み込み直してください。`, en: `The display is out of date because the latest data could not be read (${unread}). Reload the page.` })}
    </p>
  );
}
