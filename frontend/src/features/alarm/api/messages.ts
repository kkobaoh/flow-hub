import { assertRecord, date, list, positive } from '../../../shared/api/wire';
import { parseLocalizedText, type LocalizedText } from '../../../shared/i18n/language';
import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';

/** サーバーに残しているメッセージ。番号は、知らせた順に 1 から付く。 */
export interface ServerMessage {
  readonly sequence: number;
  readonly at: Date;
  readonly title: LocalizedText;
  readonly detail: LocalizedText;
}

/** サーバーから届くメッセージの様子（残しているもの全部、新しい順）。増えるたびに番号が進む。 */
export interface MessagesSnapshot extends Versioned {
  readonly messages: readonly ServerMessage[];
}

function parseMessage(value: unknown): ServerMessage {
  assertRecord(value, 'メッセージ');
  const title = parseLocalizedText(value.title, 'メッセージの見出し');
  if (title.ja === '' || title.en === '') {
    throw new TypeError('メッセージの見出しが空です。');
  }
  // 中身は、空の文字でもよい
  return { sequence: positive(value.sequence, 'メッセージの番号'), at: date(value.at, 'メッセージの時刻'), title, detail: parseLocalizedText(value.detail, 'メッセージの中身') };
}

/** サーバーから届いた値を検証して、メッセージの様子にする。形が正しくなければ例外にする。 */
export function parseMessages(value: unknown): MessagesSnapshot {
  assertRecord(value, 'メッセージの様子');
  return { version: parseVersion(value.version, 'メッセージの様子'), messages: list(value.messages, 'メッセージ').map(parseMessage) };
}
