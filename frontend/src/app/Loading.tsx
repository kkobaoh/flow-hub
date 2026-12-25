import { emptyBox } from '../shared/components/forms';

/** サーバーから様子が届くまで出す。 */
export function Loading({ what }: { readonly what: string }) {
  return <p className={emptyBox}>{what}を読み込んでいます。</p>;
}
