import { defineConfig, devices } from '@playwright/test';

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
  use: { ...devices['Desktop Chrome'], baseURL: `http://localhost:${port}`, trace: 'off' },
  webServer: {
    command: `npm run dev:mock -- --port ${port} --strictPort`,
    url: `http://localhost:${port}`,
    reuseExistingServer: false,
  },
});
