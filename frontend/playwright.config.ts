import { defineConfig, devices } from '@playwright/test';

// Chromium の場所を変える（PLAYWRIGHT_CHROMIUM_PATH）。Playwright の版と合う Chromium が、別の場所にしかない環境（クラウドの
// 開発環境など）で使う。ないときは、npx playwright install で入れたものを使う（Node の型は入れていないので、process は自分で型を付ける）
const chromiumPath = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env.PLAYWRIGHT_CHROMIUM_PATH;
const launchOptions = chromiumPath ? { executablePath: chromiumPath } : {};

// 開発で使う 5173 や、ほかの確かめで起こすサーバー（5174、5175 など）と重ならないポートにする
const port = 5190;
const apiPort = 5199;
/** E2E で起こす Api（テストから AGV の役をするときにも使う）。 */
export const api = `http://localhost:${apiPort}`;
export const screenSessionFile = 'test-results/.auth/screen.json';

/**
 * サーバーの状態（設定、記録、運転状態、AGV）を変える spec。互いの変更で落ちないように、1つずつ流す。新しい spec が状態を変えるなら、ここに足す。
 * 自分専用の利用者だけを変えるもの（sessionExpiry）は、入れなくてよい。
 */
const changes = /(?:adversarial|agvOperations|configuration|connection|works)\.spec\.ts/;

/** E2E 用の DB（SQLite）のフォルダー（Api のフォルダーから見た場所）。開発用の DB とは分ける。空なら、開発用の初期データが入る。 */
const database = '../../frontend/.e2e-data';

/**
 * E2E のあいだの Api のログを書き出すファイル（Api のフォルダーから見た場所）。テストの出力は増やさず、たまに落ちたときに、その回のログをあとから読む
 * （設定の保存を版で断ったかなど。2026-12-20）。test-results は、テストの始めに Playwright が空にするので、使わない。流すたびに書き直す。
 */
const apiLogDirectory = '../../frontend/.e2e-logs';
const apiLogFile = `${apiLogDirectory}/api.log`;

/**
 * 画面を本物のブラウザーで開いて確かめる E2E テスト（npm run e2e）。
 * ふだんの npm test（Vitest）には含めない。サーバー（FlowHub.Api）と開発用のサーバーは、テストが自分で起こす。
 * PC の幅（chromium、changes）と、スマートフォンの幅（phone。phone.spec.ts だけ）で流す。
 * どのテストも1つの Api と DB を使うので、サーバーの状態を変えるもの（changes）は1つずつ流し、見るだけのもの（chromium、phone）は並べて流す。
 */
export default defineConfig({
  testDir: 'e2e',
  fullyParallel: true,
  reporter: 'list',
  use: { baseURL: `http://localhost:${port}`, trace: 'off', launchOptions },
  projects: [
    { name: 'setup', use: { ...devices['Desktop Chrome'] }, testMatch: /setup\.spec\.ts/ },
    { name: 'chromium', dependencies: ['setup'], use: { ...devices['Desktop Chrome'], storageState: screenSessionFile }, testIgnore: [/(?:phone|setup)\.spec\.ts/, changes] },
    { name: 'changes', dependencies: ['setup'], fullyParallel: false, workers: 1, use: { ...devices['Desktop Chrome'], storageState: screenSessionFile }, testMatch: changes },
    { name: 'phone', dependencies: ['setup'], use: { ...devices['Pixel 7'], storageState: screenSessionFile }, testMatch: /phone\.spec\.ts/ },
  ],
  webServer: [
    {
      // 前の回の状態（コントロールステータスなど）が残らないように、E2E 用の DB を消してから起こす。ログのフォルダーは、なければ作る
      // ログは、ファイルに書き出す（Windows の cmd でも、> と 2>&1 で同じに書ける）
      command: `node -e "const fs = require('fs'); fs.rmSync('${database}', { recursive: true, force: true }); fs.mkdirSync('${apiLogDirectory}', { recursive: true })" && dotnet run --no-launch-profile > ${apiLogFile} 2>&1`,
      cwd: '../src/FlowHub.Api',
      url: `${api}/system/status`,
      timeout: 180_000,
      // いつも、この設定で起こし直す（起こしたままの別のサーバーを使うと、つなぐ先や DB が違ってしまう）
      reuseExistingServer: false,
      env: {
        ASPNETCORE_ENVIRONMENT: 'Development',
        ASPNETCORE_URLS: api,
        Database__SqliteDirectory: database,
        Identity__SetupPassword: 'e2e-only-setup-password',
        // ワークの仮の相手が、すぐ入庫するようにする（works.spec.ts。ローダーの置ける数の 2 個まで）
        Simulator__WorkEntryInterval: '00:00:02',
      },
    },
    {
      command: `npm run dev -- --port ${port} --strictPort`,
      url: `http://localhost:${port}`,
      reuseExistingServer: false,
      env: { FLOWHUB_API_URL: api },
    },
  ],
});
