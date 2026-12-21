import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { api, screenSessionFile } from '../playwright.config';
import { collectErrors } from './errors';

/**
 * 敵対するテスト：画面とサーバーを、使う人・通信・現場の側から壊そうとして、壊れない（何も変えずに断り、わけを出す）ことを確かめる。
 * - 競合と連打：2人が同じものを同時に直す・消す、保存した直後にすぐ直す、送っている途中にもう一度送る。
 * - 通信の異常：応答が来ない・遅すぎる・500、つながりが切れて戻る。
 * - 不正な入力と権限：HTML のような名前、空白だけの名前、画面を通さずに保存の口を呼ぶ（CSRF なし、版なし、古い版、権限なし）。
 * - 現場からの変な知らせ：知らない AGV、読めない通知、古い連番の通知。
 *
 * 設定の版はタブごとなので（docs/domain/system.md「設定を2人が同時に保存したとき」）、ほかの E2E が使っていないタブ（ワークのサイズ）だけを使い、
 * このファイルの中は順に流す（並べて流すと、互いの保存で「ほかの人が変えました」になる）。名前は adv- で始め、最後に消す。
 */
test.describe.configure({ mode: 'serial' });

const SIZES_TAB = 'ワークのサイズ';

/** 消耗品の構成の、ワークのサイズのタブを開く。 */
async function openSizes(page: Page): Promise<void> {
  await page.goto('/#/consumableConfig');
  await page.getByRole('tab', { name: SIZES_TAB }).click();
  await expect(page.getByRole('button', { name: 'ワークのサイズを加える' })).toBeEnabled();
}

const sizeRow = (page: Page, name: string) => page.getByRole('row', { name: new RegExp(`^${escapeRegExp(name)}`) });

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

/** 加える画面を開いて、名前を入れて保存する（開くところと保存するところを分けたいときは、使わない）。 */
async function addSize(page: Page, name: string): Promise<void> {
  await page.getByRole('button', { name: 'ワークのサイズを加える' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: 'ワークのサイズの名前' }).fill(name);
  await dialog.getByRole('button', { name: 'ワークのサイズを保存する' }).click();
}

/** 表にあれば消す（後片づけ。なければ何もしない）。 */
async function removeSizeIfAny(page: Page, name: string): Promise<void> {
  const row = sizeRow(page, name);
  if ((await row.count()) === 0) return;
  await row.getByRole('button', { name: '消す' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'ワークのサイズを消す' }).click();
  await expect(row).toHaveCount(0);
}

/** 画面のつながり（SignalR）に届いた様子から、そのタブの今の版を拾う（画面を通さずに保存の口を呼ぶテストのため）。 */
function watchRevision(page: Page, tab: string): () => string | null {
  let latest: string | null = null;
  const pattern = new RegExp(`"${tab}":"([^"]+)"`, 'g');
  page.on('response', async (response) => {
    if (!response.url().includes('/hubs/screen')) return;
    const body = await response.text().catch(() => '');
    for (const match of body.matchAll(pattern)) latest = match[1];
  });
  return () => latest;
}

/** CSRF のトークン（ログインしているセッションのもの）。 */
async function csrfToken(request: APIRequestContext): Promise<string> {
  const session = await request.get('/identity/user/session');
  expect(session.ok()).toBe(true);
  return ((await session.json()) as { requestToken: string }).requestToken;
}

// ---- 競合と連打 ----

test('2人が同じタブを同時に直すと、あとから保存したほうを「ほかの人が変えました」で断り、開き直せば保存できる', async ({ page, context }) => {
  const errors = collectErrors(page);
  const other = await context.newPage();
  const otherErrors = collectErrors(other);
  await openSizes(page);
  await openSizes(other);

  // A が加える画面を開いたまま、B が先に保存する
  await page.getByRole('button', { name: 'ワークのサイズを加える' }).click();
  await addSize(other, 'adv-size-b');
  await expect(sizeRow(page, 'adv-size-b')).toBeVisible(); // A の表にも届く（入れかけの値は、入力の画面が持っている）

  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: 'ワークのサイズの名前' }).fill('adv-size-a');
  await dialog.getByRole('button', { name: 'ワークのサイズを保存する' }).click();

  await expect(page.getByText(/ほかの人が.*保存しませんでした/)).toBeVisible();
  await expect(sizeRow(page, 'adv-size-a')).toHaveCount(0);

  await addSize(page, 'adv-size-a'); // 開き直せば、今の版で保存できる
  await expect(sizeRow(page, 'adv-size-a')).toBeVisible();
  await expect(sizeRow(other, 'adv-size-a')).toBeVisible();

  await removeSizeIfAny(page, 'adv-size-a');
  await removeSizeIfAny(page, 'adv-size-b');
  expect(errors).toEqual([]);
  expect(otherErrors).toEqual([]);
});

test('2人が同じものを消すと、先に消したほうだけが通り、あとのほうは何も変えずに断られる', async ({ page, context }) => {
  const errors = collectErrors(page);
  const other = await context.newPage();
  const otherErrors = collectErrors(other);
  await openSizes(page);
  await addSize(page, 'adv-size-twice');
  await expect(sizeRow(page, 'adv-size-twice')).toBeVisible();
  await openSizes(other);

  // 両方が、消すかの確かめを開いてから、A が先に消す
  await sizeRow(page, 'adv-size-twice').getByRole('button', { name: '消す' }).click();
  await sizeRow(other, 'adv-size-twice').getByRole('button', { name: '消す' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'ワークのサイズを消す' }).click();
  await expect(sizeRow(page, 'adv-size-twice')).toHaveCount(0);

  // B の確かめは、もうないものなので、送らずに閉じて知らせる
  await expect(other.getByRole('alertdialog')).toHaveCount(0);
  await expect(other.getByText(/adv-size-twice は、もうありません/)).toBeVisible();
  expect(errors).toEqual([]);
  expect(otherErrors).toEqual([]);
});

test('保存した直後に同じタブを直しても、自分の保存で「ほかの人が変えました」にならない', async ({ page }) => {
  // 保存の途中に画面へ送る様子を読むと「新しいデータ・古い版」が届き、すぐ直すと断られていた（2026-12-20 にこのテストで見つけた）
  const errors = collectErrors(page);
  await openSizes(page);
  for (let i = 0; i < 5; i++) {
    const name = `adv-size-quick-${i}`;
    await addSize(page, name);
    await expect(sizeRow(page, name)).toBeVisible();
    await sizeRow(page, name).getByRole('button', { name: '消す' }).click(); // 表に出たら、すぐ消す
    await page.getByRole('alertdialog').getByRole('button', { name: 'ワークのサイズを消す' }).click();
    await expect(sizeRow(page, name)).toHaveCount(0);
  }
  await expect(page.getByText(/ほかの人が/)).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('送っている途中は、もう一度送れず、同じものが2つにならない', async ({ page }) => {
  const errors = collectErrors(page);
  await openSizes(page);
  // 応答を遅らせて、送っている途中を長くする（サーバーには、すぐ届けている）
  await page.route('**/configuration/work-sizes', async (route) => {
    const response = await route.fetch();
    await new Promise((resolve) => setTimeout(resolve, 1500));
    await route.fulfill({ response });
  });

  await addSize(page, 'adv-size-slow');
  const add = page.getByRole('button', { name: 'ワークのサイズを加える' });
  await expect(add).toBeDisabled(); // 送っている途中は、加える画面を開けない

  await expect(sizeRow(page, 'adv-size-slow')).toHaveCount(1);
  await expect(add).toBeEnabled();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await page.unroute('**/configuration/work-sizes');
  await removeSizeIfAny(page, 'adv-size-slow');
  expect(errors).toEqual([]);
});

// ---- 通信の異常 ----

test('保存の応答が待つ時間を過ぎても来ないと、届いたかわからないと出す（保存できたかもしれないので、できなかったとは言わない）', async ({ page }) => {
  test.setTimeout(60_000);
  const errors = collectErrors(page);
  await openSizes(page);
  // サーバーには届けて保存させるが、応答は画面が待つ時間（10秒）を過ぎてから返す
  await page.route('**/configuration/work-sizes', async (route) => {
    const response = await route.fetch();
    await new Promise((resolve) => setTimeout(resolve, 12_000));
    await route.fulfill({ response }).catch(() => undefined);
  });

  await addSize(page, 'adv-size-late');

  await expect(page.getByText(/保存できたかわかりません/)).toBeVisible({ timeout: 20_000 });
  await expect(page.getByText(/保存できませんでした/)).toHaveCount(0); // 知ったかぶりをしない（基本の原則2）
  await expect(sizeRow(page, 'adv-size-late')).toBeVisible(); // 実は保存できていた（表示は、サーバーの様子で直る）
  await page.unroute('**/configuration/work-sizes');
  await removeSizeIfAny(page, 'adv-size-late');
  expect(errors.filter((e) => !e.includes('Failed to fetch') && !e.includes('aborted'))).toEqual([]);
});

test('保存の口が 500 を返しても、画面は壊れず、何も変わっていないことを表で確かめられる', async ({ page }) => {
  const errors = collectErrors(page);
  await openSizes(page);
  await page.route('**/configuration/work-sizes', (route) => route.fulfill({ status: 500, body: 'boom' }));

  await addSize(page, 'adv-size-500');

  await expect(page.getByText(/保存できたかわかりません/)).toBeVisible();
  await expect(sizeRow(page, 'adv-size-500')).toHaveCount(0); // サーバーには届いていない
  await expect(page.getByRole('button', { name: 'ワークのサイズを加える' })).toBeEnabled(); // また操作できる
  await page.unroute('**/configuration/work-sizes');
  expect(errors.filter((e) => !e.includes('500'))).toEqual([]);
});

test('サーバーとのつながりが切れると、つながっていないと出して操作を止め、戻ると元に戻る', async ({ browser, baseURL }) => {
  test.setTimeout(90_000);
  const context = await browser.newContext({ baseURL, storageState: screenSessionFile });
  try {
    const page = await context.newPage();
    await openSizes(page);

    await context.setOffline(true);
    await expect(page.getByText(/サーバーとつながっていません/)).toBeVisible({ timeout: 45_000 });
    await expect(page.getByRole('button', { name: 'ワークのサイズを加える' })).toBeDisabled();

    await context.setOffline(false);
    await expect(page.getByText(/サーバーとつながっていません/)).toHaveCount(0, { timeout: 45_000 });
    await expect(page.getByRole('button', { name: 'ワークのサイズを加える' })).toBeEnabled();
  } finally {
    await context.close();
  }
});

// ---- 不正な入力と権限 ----

test('HTML のような名前は文字のまま出して動かさず、空白だけの名前は保存させない', async ({ page }) => {
  const errors = collectErrors(page);
  let dialogOpened = false;
  page.on('dialog', async (d) => {
    dialogOpened = true;
    await d.dismiss();
  });
  await openSizes(page);
  const tricky = 'adv-<img src=x onerror="window.__advXss=1">';

  await addSize(page, tricky);

  await expect(sizeRow(page, tricky)).toBeVisible(); // 文字のまま
  expect(await page.evaluate(() => (window as unknown as { __advXss?: number }).__advXss)).toBeUndefined();
  expect(dialogOpened).toBe(false);

  await page.getByRole('button', { name: 'ワークのサイズを加える' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: 'ワークのサイズの名前' }).fill('   ');
  await expect(dialog.getByRole('button', { name: 'ワークのサイズを保存する' })).toBeDisabled();
  await dialog.getByRole('button', { name: 'やめる' }).click();

  await removeSizeIfAny(page, tricky);
  expect(errors).toEqual([]);
});

test('画面を通さずに保存の口を呼んでも、CSRF・版・権限がなければ何も変えない', async ({ page, request, browser, baseURL }) => {
  const revision = watchRevision(page, 'workSize');
  await openSizes(page);
  await expect.poll(revision).not.toBeNull();
  const token = await csrfToken(page.request);
  const add = (headers: Record<string, string>, name: string) =>
    page.request.post('/configuration/work-sizes', { data: { id: name }, headers });

  // CSRF のトークンなし（版は今のもの）
  expect((await add({ 'X-FlowHub-Revision': revision()! }, 'adv-forged-1')).status()).toBe(400);
  // 版なし
  const noRevision = await add({ 'X-FlowHub-CSRF': token }, 'adv-forged-2');
  expect(noRevision.status()).toBe(400);
  expect(await noRevision.json()).toEqual({ result: 'invalid' });
  // 古い・でたらめな版
  const forged = await add({ 'X-FlowHub-CSRF': token, 'X-FlowHub-Revision': 'not-a-revision' }, 'adv-forged-3');
  expect(await forged.json()).toEqual({ result: 'stale' });

  // 権限のない人（閲覧のみ）が、今の版と自分の CSRF トークンで呼ぶ
  const userId = 'adv-viewer';
  const adminToken = await csrfToken(request);
  const created = await request.post('/identity/user/users', { data: { userId }, headers: { 'X-FlowHub-CSRF': adminToken } });
  const { result: added } = (await created.json()) as { result: string };
  expect(['created', 'duplicate']).toContain(added); // 流し直したときは、もういる（どちらも 200 と result。2026-12-21）
  if (added === 'created') {
    const viewer = await browser.newContext({ baseURL });
    try {
      const form = await viewer.request.get('/identity/user/form');
      const login = await viewer.request.post('/identity/user/login', {
        data: { userId, password: ((await created.json()) as { temporaryPassword: string }).temporaryPassword },
        headers: { 'X-FlowHub-CSRF': ((await form.json()) as { requestToken: string }).requestToken },
      });
      expect(login.ok()).toBe(true);
      const viewerToken = await csrfToken(viewer.request);
      await viewer.request.post('/identity/user/initial-password', { data: { password: 'adv-viewer-password' }, headers: { 'X-FlowHub-CSRF': viewerToken } });
      const denied = await viewer.request.post('/configuration/work-sizes', {
        data: { id: 'adv-forged-4' },
        headers: { 'X-FlowHub-CSRF': await csrfToken(viewer.request), 'X-FlowHub-Revision': revision()! },
      });
      expect(denied.status()).toBe(403);
    } finally {
      await viewer.close();
    }
  }

  await page.reload();
  await page.getByRole('tab', { name: SIZES_TAB }).click();
  for (const name of ['adv-forged-1', 'adv-forged-2', 'adv-forged-3', 'adv-forged-4']) {
    await expect(sizeRow(page, name)).toHaveCount(0);
  }
});

// ---- 現場からの変な知らせ ----

test('知らない AGV や読めない通知を送っても、断るか無視して、画面は壊れない', async ({ page, request }) => {
  const errors = collectErrors(page);
  await page.goto('/');
  const agv = page.locator('[data-agv="AG0001"]');
  await expect(agv).toBeVisible();

  const notify = (serial: string, data: unknown) => request.post(`${api}/agv/${serial}/notifications`, { data });
  expect((await notify('ADV-NOBODY', { type: 'battery', percent: 50 })).status()).toBe(404); // 登録していない AGV
  expect((await notify('AG0001', { type: 'teleported' })).status()).toBe(400); // 知らない種類
  expect((await notify('AG0001', { type: 'moved', direction: 'sideways', panel: 'X', number: 1 })).status()).toBe(400); // 知らない向き
  expect((await notify('AG0001', { type: 'battery', percent: 50, sequence: 0 })).status()).toBe(400); // 読めない連番
  expect((await request.post(`${api}/agv/AG0001/notifications`, { data: '{ broken', headers: { 'Content-Type': 'application/json' } })).status()).toBe(400);
  expect((await notify('AG0001', { type: 'moved', direction: 'forward', panel: 'NOWHERE', number: 999_999 })).status()).toBe(204); // 渡していない番号は無視

  await agv.click();
  await expect(page.locator('[data-agv-card]')).toContainText('位置がわからない'); // 動いたことにしない
  expect(errors).toEqual([]);
});

test('古い連番・同じ連番の充電残量は無視して、新しいほうを出し続ける', async ({ page, request }) => {
  const errors = collectErrors(page);
  const notify = (data: unknown) => request.post(`${api}/agv/AG0001/notifications`, { data });
  expect((await notify({ type: 'battery', percent: 61, charging: false, sequence: 1_000 })).status()).toBe(204);
  expect((await notify({ type: 'battery', percent: 12, charging: false, sequence: 999 })).status()).toBe(204); // 古い
  expect((await notify({ type: 'battery', percent: 13, charging: false, sequence: 1_000 })).status()).toBe(204); // 同じ

  await page.goto('/');
  await page.locator('[data-agv="AG0001"]').click();
  await expect(page.locator('[data-agv-card]')).toContainText('61%');
  expect(errors).toEqual([]);
});
