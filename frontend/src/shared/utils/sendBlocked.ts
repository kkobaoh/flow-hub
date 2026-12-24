/**
 * 操作を押せない（送れない）わけの文。どの画面でも同じ言い方にする（docs/screens.md「押せないわけの文」）。
 */

/** パーミッションがない。what は「AGV を消す」「ワークの手直し」など、することの名前。 */
export const needsPermission = (what: string): string => `${what}には、操作権限が必要です。`;

/** サーバーとつながっていない。cannot は「AGV を加えたり変えたりできません」など、できないこと。 */
export const offlineText = (cannot: string): string => `サーバーとつながっていないので、${cannot}。`;

/** 前の操作を送って、結果を待っている。 */
export const WAITING_TEXT = '送って、結果を待っています。';

/**
 * 今は送れないわけ（送れるなら null）。押しても直らない順に、権限（denied）、つながり（offline）、送っている途中（sending）の1つを返す。
 * denied と offline は、当てはまるときの文か、当てはまらなければ null。
 */
export function sendBlockedReason(denied: string | null, offline: string | null, sending: boolean): string | null {
  return denied ?? offline ?? (sending ? WAITING_TEXT : null);
}
