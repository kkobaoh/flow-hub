import { parseVersion, type Versioned } from '../../../shared/realtime/versioned';

/** 運転状態。サーバーの <c>GET /system/status</c> と、ハブの <c>systemStatus</c> と同じ言葉。 */
export type RunState = 'started' | 'stopped';

/** サーバーから届く運転状態の様子。変わるたびに番号が進む。 */
export interface SystemStatusSnapshot extends Versioned {
  readonly state: RunState;
}

/** サーバーから届いた値を検証して、運転状態の様子にする。形が正しくなければ例外にする。 */
export function parseSystemStatus(value: unknown): SystemStatusSnapshot {
  if (typeof value !== 'object' || value === null) {
    throw new TypeError('運転状態の様子の形が正しくありません。');
  }
  const { version, state } = value as Record<string, unknown>;
  if (state !== 'started' && state !== 'stopped') {
    throw new TypeError(`知らない運転状態です（${String(state)}）。`);
  }
  return { version: parseVersion(version, '運転状態の様子'), state };
}
