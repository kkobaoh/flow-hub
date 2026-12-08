import type { SnapshotKind } from '../realtime/link';

const LABELS: Record<SnapshotKind, string> = {
  systemStatus: '運転状態',
  agvs: 'AGV',
  messages: 'メッセージ',
  map: 'マップ',
  equipment: '装置とストッカー',
  transports: '搬送の一覧',
  consumables: '消耗品',
  fleet: 'AGV の登録',
  configuration: '消耗品の構成',
  works: 'ワーク',
};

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
  return (
    <p role="alert" className="m-0 bg-attention px-3 py-2 text-center text-sm font-bold text-white sm:px-5">
      {kinds.map((k) => LABELS[k]).join('、')} の様子を読めなかったので、表示は最新ではありません。読み込み直してください。
    </p>
  );
}
