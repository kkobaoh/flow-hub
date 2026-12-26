import { say } from '../shared/i18n/language';
import { emptyBox } from '../shared/components/forms';

/** サーバーから様子が届くまで出す。 */
export function Loading({ what }: { readonly what: string }) {
  return <p className={emptyBox}>{say({ ja: `${what}を読み込んでいます。`, en: `Loading ${what}.` })}</p>;
}
