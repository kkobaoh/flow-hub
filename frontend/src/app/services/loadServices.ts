import type { AppServices } from './appServices';
import { createRealServices } from './appServices';

/**
 * モックで動かすか。.env の VITE_SERVICES で選ぶ（npm run dev は本物、npm run dev:mock と npm run e2e:mock はモック）。
 * ビルドのときに値が決まるので、本番のビルドでは false になり、モックの部品はビルドに入らない。
 */
export const MOCK_SERVICES: boolean = import.meta.env.VITE_SERVICES === 'mock';

/**
 * 画面が外とやり取りする部品を組み立てる。組み立てるのは、ここだけ。
 * モックは、使うときだけ読み込む。
 */
export async function loadServices(): Promise<AppServices> {
  if (import.meta.env.VITE_SERVICES === 'mock') {
    const { createMockServices } = await import('./mock/mockServices');
    return createMockServices();
  }
  return createRealServices();
}
