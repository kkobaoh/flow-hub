import { useState } from 'react';
import type { RunCommandResult, StartRefusal } from '../../features/system/api/runCommands';
import type { ServerLink } from '../realtime/link';

/** 運転の切り替えを送れなかったときに出すメッセージ。 */
const commandFailed = {
  start: { title: 'スタートできたかわかりません', detail: 'サーバーから応答がなかったか、受け付けられませんでした。表示の運転状態を確かめてください。' },
  stop: { title: '停止できたかわかりません', detail: 'サーバーから応答がなかったか、受け付けられませんでした。表示の運転状態を確かめてください。' },
} as const;

/** 運転の切り替えを、権限がなくて断られたときの知らせ（届いたかわからないとはしない）。 */
const commandForbidden = {
  start: { title: '運転をスタートする権限がありません', detail: 'スタートしていません。権限は、管理者に確かめてください。' },
  stop: { title: '運転を停止する権限がありません', detail: '停止していません。権限は、管理者に確かめてください。' },
} as const;

/** スタートを、わけを付けて断られたときの知らせ（docs/screens.md「画面とサーバーの通信」）。 */
const START_REFUSED: Readonly<Record<StartRefusal, { readonly title: string; readonly detail: string }>> = {
  mapPublishing: { title: 'マップを公開中です。', detail: '公開後にもう一度スタートしてください。' },
  mapNeedsRepublish: { title: '公開中のマップが、今の決まりに合いません。', detail: 'マップの編集で直して、公開し直してからスタートしてください。' },
  mapNotPublished: { title: 'マップを公開してください。', detail: 'マップがまだ公開されていないので、スタートしていません。マップの編集で公開してからスタートしてください。' },
};

/** 運転の切り替え。表示は、サーバーから届いた様子で変える。送れなかったら tell で知らせる（やり直さない）。 */
export function useRunSwitch(link: ServerLink, tell: (message: { readonly title: string; readonly detail: string }) => void) {
  const [sending, setSending] = useState(false);
  const send = async (kind: 'start' | 'stop') => {
    setSending(true);
    let result: RunCommandResult;
    try {
      result = await (kind === 'start' ? link.startSystem() : link.stopSystem());
    } finally {
      setSending(false);
    }
    if (result !== 'ok') {
      tell(result === 'failed' ? commandFailed[kind] : result === 'forbidden' ? commandForbidden[kind] : START_REFUSED[result]);
    }
  };
  return { sending, send };
}
