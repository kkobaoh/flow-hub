import { say, type LocalizedText } from '../../shared/i18n/language';
import { useState } from 'react';
import type { RunCommandResult, StartRefusal } from '../../features/system/api/runCommands';
import type { ServerLink } from '../realtime/link';

/** 運転の切り替えの知らせ（言語ごとの文。出すときに、今の言語を選ぶ）。 */
interface RunNotice {
  readonly title: LocalizedText;
  readonly detail: LocalizedText;
}

/** 運転の切り替えを送れなかったときに出すメッセージ。 */
const commandFailed = {
  start: { title: { ja: 'スタートできたかわかりません', en: 'Unknown whether the system started' }, detail: { ja: 'サーバーから応答がなかったか、受け付けられませんでした。表示の運転状態を確かめてください。', en: 'The server did not respond or did not accept the request. Check the run status shown.' } },
  stop: { title: { ja: '停止できたかわかりません', en: 'Unknown whether the system stopped' }, detail: { ja: 'サーバーから応答がなかったか、受け付けられませんでした。表示の運転状態を確かめてください。', en: 'The server did not respond or did not accept the request. Check the run status shown.' } },
} as const;

/** 運転の切り替えを、権限がなくて断られたときの知らせ（届いたかわからないとはしない）。 */
const commandForbidden = {
  start: { title: { ja: '運転をスタートする権限がありません', en: 'You do not have permission to start the system' }, detail: { ja: 'スタートしていません。権限は、管理者に確かめてください。', en: 'It was not started. Ask an administrator about your permissions.' } },
  stop: { title: { ja: '運転を停止する権限がありません', en: 'You do not have permission to stop the system' }, detail: { ja: '停止していません。権限は、管理者に確かめてください。', en: 'It was not stopped. Ask an administrator about your permissions.' } },
} as const;

/** スタートを、わけを付けて断られたときの知らせ（docs/screens.md「画面とサーバーの通信」）。 */
const START_REFUSED: Readonly<Record<StartRefusal, RunNotice>> = {
  mapPublishing: { title: { ja: 'マップを公開中です。', en: 'A map is being published' }, detail: { ja: '公開後にもう一度スタートしてください。', en: 'Start the system again after publishing finishes.' } },
  mapNeedsRepublish: { title: { ja: '公開中のマップが、今の決まりに合いません。', en: 'The published map does not meet the current rules' }, detail: { ja: 'マップの編集で直して、公開し直してからスタートしてください。', en: 'Correct it in map editing, publish it again, then start the system.' } },
  mapNotPublished: { title: { ja: 'マップを公開してください。', en: 'Publish a map' }, detail: { ja: 'マップがまだ公開されていないので、スタートしていません。マップの編集で公開してからスタートしてください。', en: 'No map has been published yet, so the system was not started. Publish one in map editing, then start the system.' } },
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
      const { title, detail } = result === 'failed' ? commandFailed[kind] : result === 'forbidden' ? commandForbidden[kind] : START_REFUSED[result];
      tell({ title: say(title), detail: say(detail) });
    }
  };
  return { sending, send };
}
