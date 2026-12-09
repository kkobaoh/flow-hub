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
  await dialog.getByRole('combobox', { name: '所在' }).selectOption({ label: 'ST0001' });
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

test('AGV のカードに、順番待ちの相手を出す', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/');

  await page.getByRole('button', { name: /AG0001/ }).first().click();

  await expect(page.getByText('順番待ち（AG0002 が P4 を通るのを待っています）')).toBeVisible();
  expect(errors).toEqual([]);
});

test('ワーク：要確認のワークは加工のリクエストを出し直せ、所在不明のワークは所在を直せる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/works');

  const checking = page.getByRole('row', { name: /W-0103/ });
  await expect(checking).toContainText('装置 BB0001（要確認）');
  await checking.getByRole('button', { name: '加工のリクエストを出し直す' }).click();
  await expect(checking).toContainText('装置 BB0001（加工中）');
  await expect(checking.getByRole('button', { name: '加工のリクエストを出し直す' })).toHaveCount(0);

  const lost = page.getByRole('row', { name: /W-0098/ });
  await expect(lost).toContainText('所在不明（受け渡しの途中で取りやめた）');
  await lost.getByRole('button', { name: '所在を直す' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('combobox', { name: '所在の種類' }).selectOption('装置の上で加工が終わった');
  await dialog.getByRole('combobox', { name: '装置' }).selectOption('BB0001');
  await dialog.getByRole('textbox', { name: '終わった工程の数（全 2）' }).fill('2');
  await dialog.getByRole('button', { name: '所在を保存する' }).click();

  await expect(dialog).toHaveCount(0);
  await expect(lost).toContainText('装置 BB0001（加工が終わった）');
  await expect(lost).toContainText('全 2 工程が終わった');
  await expect(lost.getByRole('button', { name: '所在を直す' })).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('許可を断った搬送は、わけを出し、許可を頼み直せる', async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto('/#/transports');

  await page.getByRole('tab', { name: /走っている/ }).click();
  const row = page.getByRole('row', { name: /#13/ });
  await expect(row).toContainText('受け渡しの許可を断りました（ストッカーに空いているスロットが足りません：T-0903）');
  // 停止中は押せず、理由を出す
  await expect(row.getByRole('button', { name: '許可を頼み直す' })).toBeDisabled();
  await expect(row).toContainText('停止中は受け渡しの許可を出しません。スタートしてから頼み直してください。');

  // マップの画面でスタートしてから、搬送の一覧に戻る（ハッシュだけ変えるので、見本の世界はそのまま）
  await page.goto('/#/');
  const runSwitch = page.getByRole('group', { name: '運転状態' });
  await runSwitch.getByRole('button', { name: /スタート/ }).click();
  const start = page.getByRole('alertdialog');
  if (await start.isVisible()) {
    await start.getByRole('button', { name: /スタート/ }).click();
  }
  await expect(page.locator('header [role="status"]')).toContainText('運転中');
  await page.goto('/#/transports');
  await page.getByRole('tab', { name: /走っている/ }).click();
  await row.getByRole('button', { name: '許可を頼み直す' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: '許可を頼み直す' }).click();

  await expect(page.getByRole('status').filter({ hasText: '許可を出しました。受け渡しを進めます。' })).toBeVisible();
  await expect(row.getByRole('button', { name: '許可を頼み直す' })).toHaveCount(0);
  expect(errors).toEqual([]);
});
