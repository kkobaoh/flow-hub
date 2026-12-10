import { useEffect, useReducer, useState } from 'react';
import type { ConnectionState, ServerLink } from './link';
import { handlerName, snapshotKinds, type SnapshotHandlers, type SnapshotKind, type SnapshotTypes } from './snapshotKinds';
import type { StatusView } from '../../features/system/systemStatus';
import { receiveSnapshot, type SnapshotView } from '../../shared/realtime/versioned';

/** 種類ごとの、画面が持っている様子。 */
type SnapshotViews = { readonly [K in SnapshotKind]: SnapshotView<SnapshotTypes[K]> };

/**
 * 画面が持つ、サーバーとのつながりと、届いた様子（種類ごと。運転状態だけは status の名前で持つ）。
 * unreadable は、形が正しくなくて使えず、最新ではない様子の種類（使えなかった順）。その種類の正しい様子が届いたら外す。
 */
export type ServerView = {
  readonly connection: ConnectionState;
  readonly status: StatusView;
  readonly unreadable: readonly SnapshotKind[];
} & Omit<SnapshotViews, 'systemStatus'>;

/** 様子を変えるきっかけ（ある種類の様子が届いた、つながりが切れた）。 */
type ViewsInput = { readonly [K in SnapshotKind]: { readonly type: 'snapshot'; readonly kind: K; readonly snapshot: SnapshotTypes[K] } }[SnapshotKind] | { readonly type: 'disconnected' };

const initialViews = Object.fromEntries(snapshotKinds.map((kind) => [kind, { kind: 'waiting' }])) as unknown as SnapshotViews;

/** ある種類の様子を進める（versioned.ts の receiveSnapshot）。変わらなければ、元のものを返す。 */
function advance<K extends SnapshotKind>(views: SnapshotViews, kind: K, input: { readonly type: 'snapshot'; readonly snapshot: SnapshotTypes[K] } | { readonly type: 'disconnected' }): SnapshotViews {
  const before: SnapshotView<SnapshotTypes[K]> = views[kind];
  const after = receiveSnapshot(before, input);
  return after === before ? views : ({ ...views, [kind]: after } as SnapshotViews);
}

function receiveViews(views: SnapshotViews, input: ViewsInput): SnapshotViews {
  switch (input.type) {
    case 'snapshot':
      return advance(views, input.kind, input);
    case 'disconnected':
      return snapshotKinds.reduce((next, kind) => advance(next, kind, input), views);
    default:
      throw new Error(`知らないきっかけです: ${JSON.stringify(input satisfies never)}`);
  }
}

/**
 * サーバーとつなぎ、つながりの様子と、届いた様子（種類は snapshotKinds.ts の表）を持つ。部品を消したら切る。
 * 切れたら最後の様子を古いものにし、つなぎ直したら届いた様子で差し替える（versioned.ts の receiveSnapshot）。
 */
export function useServer(link: ServerLink | null): ServerView {
  const [connection, setConnection] = useState<ConnectionState>('connecting');
  const [views, dispatch] = useReducer(receiveViews, initialViews);
  const [unreadable, setUnreadable] = useState<readonly SnapshotKind[]>([]);

  useEffect(() => {
    // 正しい様子が届いたら、その種類を「最新ではない」から外す
    const fresh = (kind: SnapshotKind) => setUnreadable((kinds) => (kinds.includes(kind) ? kinds.filter((k) => k !== kind) : kinds));
    const receive = <K extends SnapshotKind>(kind: K) => (snapshot: SnapshotTypes[K]) => {
      fresh(kind);
      dispatch({ type: 'snapshot', kind, snapshot } as ViewsInput);
    };
    const snapshotHandlers = Object.fromEntries(snapshotKinds.map((kind) => [handlerName(kind), receive(kind)])) as unknown as SnapshotHandlers;
    return link?.connect({
      ...snapshotHandlers,
      onConnection: (state) => {
        setConnection(state);
        if (state !== 'connected') {
          dispatch({ type: 'disconnected' });
        }
      },
      onUnreadable: (kind) => setUnreadable((kinds) => (kinds.includes(kind) ? kinds : [...kinds, kind])),
    });
  }, [link]);

  const { systemStatus, ...others } = views;
  return { connection, status: systemStatus, ...others, unreadable };
}
