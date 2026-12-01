import { realIdentity, realSession, type IdentityClient, type SessionGuard } from '../../features/auth/identity';
import type { ServerLink } from '../realtime/link';
import { createSignalRLink } from '../realtime/signalRLink';

/**
 * 画面が外とやり取りする部品（ポート）。起動のときに、本物（サーバーとつなぐ）かモック（画面の中だけの見本）を組み立てて渡す。
 * 組み立てる場所は loadServices.ts だけにする（npm run dev と npm run dev:mock で切り替える）。
 */
export interface AppServices {
  /** 画面の様子と、業務の操作。 */
  readonly link: ServerLink;
  /** 本人とログイン、利用者とロールの管理。 */
  readonly identity: IdentityClient;
  /** ログインの見張り。 */
  readonly session: SessionGuard;
}

/** 本物の部品（FlowHub.Api とつなぐ）。 */
export function createRealServices(): AppServices {
  return { link: createSignalRLink(), identity: realIdentity, session: realSession };
}
