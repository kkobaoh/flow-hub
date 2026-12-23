import { expect, type Page } from '@playwright/test';

/** 画面で起きたエラー（コンソールとページのエラー）を集める。テストの最後に、空であることを確かめる。 */
export function collectErrors(page: Page): string[] {
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') {
      errors.push(message.text());
    }
  });
  return errors;
}

/** マップの画面で運転をスタートにする（いつも、確かめる画面が出る）。 */
export async function startRun(page: Page): Promise<void> {
  await page.getByRole('group', { name: '運転状態' }).getByRole('button', { name: 'スタート', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'スタートする' }).click();
  await expect(page.locator('header [role="status"]')).toContainText('運転中');
}
