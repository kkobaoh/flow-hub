import { expect, test, type Page } from '@playwright/test';

/** 画面で起きたエラー（コンソールとページのエラー）を集める。 */
function collectErrors(page: Page) {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') {
      errors.push(message.text());
    }
  });
  return errors;
}

test('ログインせずにマップの画面が開き、運転をスタートできる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/');

  const runSwitch = page.getByRole('group', { name: '運転状態' });
  await expect(runSwitch).toBeVisible();
  await runSwitch.getByRole('button', { name: /スタート/ }).click();
  const dialog = page.getByRole('alertdialog');
  if (await dialog.isVisible()) {
    await dialog.getByRole('button', { name: /スタート/ }).click();
  }
  await expect(page.locator('header [role="status"]')).toContainText('運転中');
  expect(errors).toEqual([]);
});

test('AGV の種類を加えると、一覧に出る', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/agvs');

  const types = page.locator('[aria-labelledby="type-title"]');
  await types.getByRole('button', { name: '種類を加える' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: '種類の ID' }).fill('mock-type');
  await dialog.getByRole('textbox', { name: '種類の名前' }).fill('モックの種類');
  await dialog.getByRole('spinbutton', { name: '前進の速さ' }).fill('600');
  await dialog.getByRole('spinbutton', { name: '後退の速さ' }).fill('300');
  await dialog.getByRole('spinbutton', { name: '回転の速さ' }).fill('45');
  await dialog.getByRole('button', { name: '種類を保存する' }).click();

  await expect(types.getByRole('row', { name: /モックの種類/ })).toBeVisible();
  expect(errors).toEqual([]);
});

test('消耗品を手入力で登録して、検索で開ける', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/consumables');

  await page.getByRole('button', { name: '手入力で登録する' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: 'ID' }).fill('MOCK-1');
  await dialog.getByRole('combobox', { name: '品種' }).selectOption('DR-5');
  await dialog.getByRole('radio', { name: '新品' }).check();
  await dialog.getByRole('combobox', { name: '所在' }).selectOption({ label: 'ST-1' });
  await dialog.getByRole('button', { name: '記録を保存する' }).click();

  await page.getByRole('searchbox').fill('MOCK-1');
  await page.getByRole('button', { name: '探す' }).click();
  await expect(page.locator('[aria-labelledby="item-title"]')).toContainText('DR-5');
  expect(errors).toEqual([]);
});

test('ユーザーとロールの管理の画面が、モックの一覧で開く', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/users');

  await expect(page.getByRole('row', { name: /admin01/ })).toBeVisible();
  expect(errors).toEqual([]);
});
