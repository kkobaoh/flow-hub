import { expect, test, type Page } from '@playwright/test';
import { collectErrors } from './errors';

/** スマートフォンの幅（playwright.config.ts の phone）で流す。 */

const screens = ['map', 'transports', 'devices', 'station', 'consumables', 'mapEdit', 'agvs', 'consumableConfig', 'users'] as const;

function viewport(page: Page): { width: number; height: number } {
  return page.viewportSize()!;
}

async function expectInside(page: Page, selector: string) {
  const box = await page.locator(selector).boundingBox();
  const v = viewport(page);
  expect(box).not.toBeNull();
  expect(box!.x).toBeGreaterThanOrEqual(0);
  expect(box!.x + box!.width).toBeLessThanOrEqual(v.width + 0.5);
}

/** 画面の下から出す欄：幅いっぱいで、下の端が画面の下に着き、高さは画面の6割まで（出てくる動きが終わるのを待つ）。 */
async function expectBottomSheet(page: Page, selector: string) {
  const v = viewport(page);
  await expect
    .poll(async () => {
      const b = await page.locator(selector).boundingBox();
      return b === null ? null : { x: Math.round(b.x), width: Math.round(b.width), bottom: Math.round(b.y + b.height), tall: b.height < v.height * 0.6 };
    })
    .toEqual({ x: 0, width: v.width, bottom: v.height, tall: true });
}

for (const screen of screens) {
  test(`${screen}：画面が横にはみ出さない`, async ({ page }) => {
    const errors = collectErrors(page);
    await page.goto(`/#/${screen}`);
    await expect(page.locator('header')).toBeVisible();

    // はみ出すと、スマートフォンのブラウザーは画面の幅（innerWidth）ごと広げるので、端末の幅と比べる
    const width = await page.evaluate(() => document.documentElement.scrollWidth);
    expect(width).toBeLessThanOrEqual(page.viewportSize()!.width);
    expect(errors).toEqual([]);
  });
}

test('メニューは画面の中に収まり、画面を選べる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/transports');

  await page.getByRole('button', { name: 'メニュー' }).tap();
  await expectInside(page, '#main-menu');
  await page.locator('[data-screen="users"]').tap();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('ユーザーとロールの管理');
  expect(errors).toEqual([]);
});

for (const width of [360, 412]) {
  test(`幅 ${width}：運転状態が届いても、メニューのボタンは動かない（動くと、押したときに空振りする）`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    // サーバーとつなぐのを止めておき、運転状態が届く前と後を比べる
    let connect: () => void = () => {};
    const held = new Promise<void>((resolve) => (connect = resolve));
    await page.route('**/hubs/**', async (route) => {
      await held;
      await route.continue();
    });
    await page.goto('/#/transports');
    const menu = page.getByRole('button', { name: 'メニュー' });
    const status = page.locator('header [role="status"]');
    await expect(status).toHaveText('運転状態を確かめています');
    const before = (await menu.boundingBox())!;

    connect();
    await expect(status).toHaveText(/^(運転中|停止中)$/);
    const after = (await menu.boundingBox())!;
    expect(after.x).toBe(before.x);
    expect(Math.abs(after.y - before.y)).toBeLessThan(8); // 狭い幅で文が折り返すと、帯の高さの分だけずれる（ボタンの高さは 44）
  });
}

test('マップ以外の画面：メッセージの列は、画面の下から出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/transports');

  await page.locator('button[aria-controls="message-rail"]').tap();
  await expectBottomSheet(page, '#message-rail');
  expect(errors).toEqual([]);
});

test('マップ：AGV を押すと、カードを画面の下から出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/');

  await page.locator('[data-agv="AG0001"]').tap();
  await expect(page.locator('[data-agv-card]')).toContainText('AG0001');
  await expectBottomSheet(page, '[data-agv-card]');
  expect(errors).toEqual([]);
});

test('マップ：メニューから、ほかの画面へ移れる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/');

  await expect(page.locator('[data-agv="AG0001"]')).toBeVisible();
  await page.getByRole('button', { name: 'メニュー' }).tap();
  await page.locator('[data-screen="station"]').tap();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('ステーションの在庫');
  expect(errors).toEqual([]);
});
