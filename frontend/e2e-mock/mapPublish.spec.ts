import { expect, test } from '@playwright/test';

/**
 * マップの公開（もとのやることリストの #27）。公開するとマップが変わるので、本物の E2E（並べて流すほかのテストとマップを共有する）ではなく、
 * テストごとにはじめの見本から始まるモックの画面で確かめる。サーバーの側の公開の決まりは、Api のテストで確かめている。
 */

test('検証で問題がなければ、確かめる画面を出して公開し、公開した版から始め直す', async ({ page }) => {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  await page.goto('/#/mapEdit');

  await expect(page.getByText('公開中：版1')).toBeVisible();
  const publish = page.getByRole('button', { name: '版2を公開する' });
  await expect(publish).toBeDisabled(); // 検証する前は公開できない

  await page.getByRole('button', { name: '確かめる（検証）' }).click();
  await expect(page.getByText('検証で見つかった問題はありません')).toBeVisible();
  await publish.click();
  await page.getByRole('alertdialog').getByRole('button', { name: '版2を公開する' }).click();

  await expect(page.getByText('公開中：版2')).toBeVisible();
  await expect(page.getByRole('button', { name: '版3を公開する' })).toBeDisabled(); // 公開した版の写しから始め直す
  expect(errors).toEqual([]);
});

test('運転中は公開できず、理由を出す', async ({ page }) => {
  await page.goto('/');
  const runSwitch = page.getByRole('group', { name: '運転状態' });
  await runSwitch.getByRole('button', { name: /スタート/ }).click();
  const dialog = page.getByRole('alertdialog');
  if (await dialog.isVisible()) {
    await dialog.getByRole('button', { name: /スタート/ }).click();
  }
  await expect(page.locator('header [role="status"]')).toContainText('運転中');

  // ページを開き直すと見本に戻るので、画面の中で移る
  await page.evaluate(() => {
    window.location.hash = '#/mapEdit';
  });
  await page.getByRole('button', { name: '確かめる（検証）' }).click();

  await expect(page.getByRole('button', { name: '版2を公開する' })).toBeDisabled();
  await expect(page.getByText('運転状態を停止にすると、公開できます。')).toBeVisible();
});
