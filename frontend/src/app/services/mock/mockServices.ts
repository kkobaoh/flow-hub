import type { AppServices } from '../appServices';
import { createMockIdentity } from './mockIdentity';
import { createMockLink } from './mockLink';
import { createMockWorld, mockHostOf } from './mockWorld';

/**
 * モックの部品（サーバーなしで、画面の中だけの見本のデータで動かす）。npm run dev:mock と npm run e2e:mock で使う。
 * ログインは、管理者として済んでいることにする。ログアウトすると、読み込み直して見本に戻る。
 * URL に `?host=standard`（ワークの搬送が上位と連携している）か `?host=standardDisconnected`（上位との通信が切れている）を付けると、その見本で動かす。
 * `?host=connected`（コネクテッド）、`?host=consumableStandard`（消耗品のスタンダード）、`?host=cell`・`?host=cellDisconnected`（上位とつなぐインテグレーテッド）も選べる（mockWorld.ts の MockHost）。
 * @param search URL の ? から後ろ（既定は、今開いているページのもの）。
 */
export function createMockServices(search: string = window.location.search): AppServices {
  return {
    link: createMockLink(createMockWorld(mockHostOf(new URLSearchParams(search).get('host')))),
    identity: createMockIdentity(),
    session: {
      watchExpired: () => {},
      watchDenied: () => () => {},
      end: () => window.location.reload(),
    },
  };
}
