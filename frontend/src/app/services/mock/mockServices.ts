import type { AppServices } from '../appServices';
import { createMockIdentity } from './mockIdentity';
import { createMockLink } from './mockLink';

/**
 * モックの部品（サーバーなしで、画面の中だけの見本のデータで動かす）。npm run dev:mock と npm run e2e:mock で使う。
 * ログインは、管理者として済んでいることにする。ログアウトすると、読み込み直して見本に戻る。
 */
export function createMockServices(): AppServices {
  return {
    link: createMockLink(),
    identity: createMockIdentity(),
    session: {
      watchExpired: () => {},
      watchDenied: () => () => {},
      end: () => window.location.reload(),
    },
  };
}
