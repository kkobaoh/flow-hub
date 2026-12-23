import { receiveSnapshot, type SnapshotInput, type SnapshotView } from '../../shared/realtime/versioned';
import type { SystemStatusSnapshot } from './api/systemStatusSnapshot';

/** 画面が持っている運転状態の様子。 */
export type StatusView = SnapshotView<SystemStatusSnapshot>;

/** 運転状態の様子を変えるきっかけ。 */
export type StatusInput = SnapshotInput<SystemStatusSnapshot>;

/** 画面に出す運転状態。届いていなければ、わからない。 */
export type RunIndicator = 'running' | 'stopped' | 'unknown';

/** 届いた運転状態の様子や、つながりの変化で、画面が持つ様子を進める（versioned.ts の receiveSnapshot）。 */
export const receiveStatus: (view: StatusView, input: StatusInput) => StatusView = receiveSnapshot;

/** 画面に出す運転状態。切れている間は、最後に受け取ったものを出す（古いことは、つながりの帯で知らせる）。 */
export function runIndicator(view: StatusView): RunIndicator {
  switch (view.kind) {
    case 'waiting':
      return 'unknown';
    case 'live':
    case 'stale':
      return view.snapshot.state === 'started' ? 'running' : 'stopped';
    default:
      throw new Error(`知らない様子です: ${JSON.stringify(view satisfies never)}`);
  }
}
