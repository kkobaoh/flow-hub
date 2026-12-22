import { defineConfig, devices } from '@playwright/test';

// Chromium の場所を変える（PLAYWRIGHT_CHROMIUM_PATH）。Playwright の版と合う Chromium が、別の場所にしかない環境（クラウドの
// 開発環境など）で使う。ないときは、npx playwright install で入れたものを使う（Node の型は入れていないので、process は自分で型を付ける）
const chromiumPath = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env.PLAYWRIGHT_CHROMIUM_PATH;
const launchOptions = chromiumPath ? { executablePath: chromiumPath } : {};

// 本物とつなぐ E2E（5190）や、開発で使う 5173 と重ならないポートにする
const port = 5191;

/**
 * 通信の部品をモックにして、サーバー（FlowHub.Api）なしで画面だけを確かめる E2E（npm run e2e:mock）。
 * 画面は npm run dev:mock と同じく、画面の中だけの見本のデータで動き、管理者としてログインしたことになる。
 * テストごとにページを開き直すので、見本のデータは毎回はじめの状態から始まる。
 */
export default defineConfig({
  testDir: 'e2e-mock',
  fullyParallel: true,
  reporter: 'list',
  use: { ...devices['Desktop Chrome'], baseURL: `http://localhost:${port}`, trace: 'off', launchOptions },
  webServer: {
    command: `npm run dev:mock -- --port ${port} --strictPort`,
    url: `http://localhost:${port}`,
    reuseExistingServer: false,
  },
});
