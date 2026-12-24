import { expect, test } from '@playwright/test';
import { screenSessionFile } from '../playwright.config';

test('初期設定は一度だけ完了でき、もう一つのセッションからは管理者を増やせない', async ({ page, browser, baseURL }) => {
  const other = await browser.newContext({ baseURL });
  try {
    const second = await other.newPage();
    await second.goto('/#/users');
    await expect(second).toHaveURL(/\/login$/);
    for (const tab of [page, second]) {
      await tab.goto('/setup');
      await tab.getByLabel('設置先のパスワード').fill('e2e-only-setup-password');
      await tab.getByRole('button', { name: 'ログイン' }).click();
      await expect(tab.getByLabel('管理者 ID')).toBeVisible();
    }
    await page.getByLabel('管理者 ID').fill('first-admin');
    await page.getByRole('button', { name: '管理者を作成する' }).click();
    await expect(page.locator('output')).toBeVisible();
    const temporary = await page.locator('output').innerText();
    await page.getByRole('button', { name: '閉じる' }).click();
    await expect(page.locator('output')).toHaveCount(0);
    await second.getByLabel('管理者 ID').fill('another-admin');
    await second.getByRole('button', { name: '管理者を作成する' }).click();
    await expect(second.getByRole('alert')).toHaveText('最初の管理者はすでに作成されています。');
    for (const tab of [page, second]) {
      await tab.goto('/login');
      await tab.getByLabel('ユーザー ID').fill('first-admin');
      await tab.getByLabel('パスワード', { exact: true }).fill(temporary);
      await tab.getByRole('button', { name: 'ログイン' }).click();
      await expect(tab.getByLabel('新しいパスワード')).toBeVisible();
    }
    await page.getByLabel('新しいパスワード').fill(' 新admin123👨‍👩‍👦');
    await page.getByRole('button', { name: '変更する' }).click();
    await expect(page.getByRole('button', { name: 'ログアウト' })).toBeVisible();
    await second.reload();
    await expect(second.getByLabel('ユーザー ID')).toBeVisible();
    await page.getByRole('button', { name: 'ログアウト' }).click();
    await page.getByLabel('ユーザー ID').fill('first-admin');
    await page.getByLabel('パスワード', { exact: true }).fill(temporary);
    await page.getByRole('button', { name: 'ログイン' }).click();
    await expect(page.getByRole('alert')).toContainText('一致しません');
    await page.getByLabel('パスワード', { exact: true }).fill(' 新admin123👨‍👩‍👦');
    await page.getByRole('button', { name: 'ログイン' }).click();
    await expect(page.getByRole('button', { name: 'ログアウト' })).toBeVisible();
    await page.goto('/#/users');
    await expect(page.getByRole('cell', { name: 'first-admin', exact: true })).toBeVisible();
    await second.getByLabel('ユーザー ID').fill('first-admin');
    await second.getByLabel('パスワード', { exact: true }).fill(' 新admin123👨‍👩‍👦');
    await second.getByRole('button', { name: 'ログイン' }).click();
    await expect(second.getByRole('button', { name: 'ログアウト' })).toBeVisible();
    await page.getByRole('button', { name: 'メニュー' }).click();
    await page.getByRole('button', { name: 'パスワードを変える' }).click();
    await page.getByLabel('現在のパスワード').fill(' 新admin123👨‍👩‍👦');
    await page.getByLabel('新しいパスワード').fill('changed-by-admin');
    await page.getByRole('button', { name: '変更する' }).click();
    await expect(page.getByText('パスワードを変更しました。')).toBeVisible();
    expect((await page.request.get('/identity/user/account')).status()).toBe(200);
    expect((await second.request.get('/identity/user/account')).status()).toBe(401);
    await second.reload();
    await page.goto('/#/users');
    await expect(page.getByRole('cell', { name: 'admin01', exact: true })).toHaveCount(0);
    await page.getByRole('tab', { name: 'ロール' }).click();
    await expect(page.getByRole('checkbox', { name: '管理者：ユーザーとロールの管理', exact: true })).toBeChecked();
    await page.getByRole('button', { name: 'ロールを加える' }).click();
    const roleDialog = page.getByRole('dialog');
    await roleDialog.getByLabel('ロールの名前').fill(' 夜勤 ');
    await roleDialog.getByRole('button', { name: 'ロールを保存する' }).click();
    const night = page.getByRole('row').filter({ has: page.getByRole('cell', { name: '夜勤', exact: true }) }).first();
    await expect(night).toContainText('8時間');
    await night.getByRole('button', { name: '変える', exact: true }).click();
    await roleDialog.getByLabel('ロールの名前').fill('夜間運用');
    await roleDialog.getByLabel('ログインしておける時間').fill('2');
    await roleDialog.getByRole('button', { name: 'ロールを保存する' }).click();
    await expect(page.getByRole('row').filter({ has: page.getByRole('cell', { name: '夜間運用', exact: true }) }).first()).toContainText('2時間');
    const manual = page.getByRole('checkbox', { name: '夜間運用：マニュアル操作（移動）', exact: true });
    await manual.check();
    const saved = page.waitForResponse(response => response.url().endsWith('/identity/user/roles/permissions'));
    await page.getByRole('button', { name: 'パーミッションを保存する' }).click();
    expect(await (await saved).json()).toEqual({ result: 'saved' }); // 成功も断りも 200 と result（2026-12-21）
    await page.reload();
    await page.getByRole('tab', { name: 'ロール' }).click();
    await expect(manual).toBeChecked();
    const viewerManual = page.getByRole('checkbox', { name: '閲覧のみ：マニュアル操作（移動）', exact: true });
    await viewerManual.check();
    await manual.uncheck();
    const rolesResponse = await page.request.get('/identity/user/roles');
    const roleList: { id: string; name: string }[] = await rolesResponse.json();
    const token = await page.request.get('/identity/user/session');
    const removed = await page.request.post('/identity/user/roles/delete', {
      headers: { 'X-FlowHub-CSRF': (await token.json()).requestToken },
      data: { roleId: roleList.find(role => role.name === '夜間運用')!.id },
    });
    expect(await removed.json()).toEqual({ result: 'deleted' });
    await page.getByRole('button', { name: 'パーミッションを保存する' }).click();
    await expect(page.getByRole('alert')).toContainText('そのロールが、もうありません（何も変えていません）。変更をすべて取り消しました。');
    await expect(manual).toHaveCount(0);
    await expect(viewerManual).not.toBeChecked();
    await page.getByRole('tab', { name: 'ユーザー', exact: true }).click();
    await page.getByRole('button', { name: 'ユーザーを加える' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('ユーザー ID').fill('operator02');
    await dialog.getByRole('button', { name: 'ユーザーを加える' }).click();
    await expect(dialog).toContainText('operator02 の仮のパスワード');
    const operatorPassword = await dialog.locator('p.select-all').innerText();
    await dialog.getByRole('button', { name: '閉じる' }).click();
    const loginForm = await second.request.get('/identity/user/form');
    const loginHeaders = { 'X-FlowHub-CSRF': (await loginForm.json()).requestToken };
    for (let attempt = 1; attempt <= 5; attempt++) {
      const denied = await second.request.post('/identity/user/login', {
        headers: loginHeaders, data: { userId: 'operator02', password: 'wrong-password' },
      });
      expect(denied.status()).toBe(attempt === 5 ? 429 : 401);
    }
    await page.reload();
    const operatorRow = page.getByRole('row').filter({ has: page.getByRole('cell', { name: 'operator02', exact: true }) });
    await expect(operatorRow).toContainText('ロック中');
    await operatorRow.getByRole('button', { name: 'ロックを外す' }).click();
    await expect(operatorRow.getByRole('button', { name: 'ロックを外す' })).toHaveCount(0);
    await second.getByLabel('ユーザー ID').fill('operator02');
    await second.getByLabel('パスワード', { exact: true }).fill(operatorPassword);
    await second.getByRole('button', { name: 'ログイン' }).click();
    await second.getByLabel('新しいパスワード').fill('operator-password');
    await second.getByRole('button', { name: '変更する' }).click();
    await expect(second.getByRole('button', { name: 'ログアウト' })).toBeVisible();
    await expect(page.getByRole('cell', { name: 'operator02', exact: true })).toBeVisible();
    await page.reload();
    await expect(page.getByLabel('operator02 のロール')).toHaveValue('viewer');
    const self = page.getByRole('row').filter({ has: page.getByRole('cell', { name: 'first-admin', exact: true }) });
    await expect(self.getByRole('button', { name: '仮のパスワードにする' })).toBeDisabled();
    const resetPath = '/identity/user/users/temporary-password';
    const adminSession = await page.request.get('/identity/user/session', { maxRetries: 1 });
    const adminToken = (await adminSession.json()).requestToken;
    expect((await page.request.post(resetPath, { data: { userId: 'operator02' } })).status()).toBe(400);
    expect((await page.request.post(resetPath, {
      headers: { 'X-FlowHub-CSRF': adminToken }, data: { userId: 'first-admin' },
    })).status()).toBe(403);
    await operatorRow.getByRole('button', { name: '仮のパスワードにする' }).click();
    await page.getByRole('alertdialog').getByRole('button', { name: '仮のパスワードにする' }).click();
    await expect(dialog).toContainText('operator02 の仮のパスワード');
    const reissued = await dialog.locator('p.select-all').innerText();
    await dialog.getByRole('button', { name: '閉じる' }).click();
    expect((await second.request.get('/identity/user/account')).status()).toBe(401);
    await second.reload();
    await second.getByLabel('ユーザー ID').fill('operator02');
    await second.getByLabel('パスワード', { exact: true }).fill(reissued);
    await second.getByRole('button', { name: 'ログイン' }).click();
    await second.getByLabel('新しいパスワード').fill('changed-again');
    await second.getByRole('button', { name: '変更する' }).click();
    await expect(second.getByRole('button', { name: 'ログアウト' })).toBeVisible();
    const firstAdminRole = page.getByLabel('first-admin のロール');
    const operatorRole = page.getByLabel('operator02 のロール');
    await expect(firstAdminRole).toBeDisabled();
    const readPermissions = async () => (await (await second.request.get('/identity/user/account')).json()).permissions as string[];
    expect(await readPermissions()).not.toContain('userAdmin');
    await second.goto('/#/map');
    await expect(second.locator('header')).toContainText('operator02（閲覧のみ）');
    await expect(second.getByRole('group', { name: '運転状態' }).getByRole('button', { name: '停止' })).toBeDisabled();
    await operatorRole.selectOption('admin');
    await expect(firstAdminRole).toBeEnabled();
    expect(await readPermissions()).toContain('userAdmin');
    await second.reload();
    await expect(second.locator('header')).toContainText('operator02（管理者）');
    await expect(second.getByRole('group', { name: '運転状態' }).getByRole('button', { name: '停止' })).toBeEnabled();
    await page.reload();
    await expect(operatorRole).toHaveValue('admin');
    await firstAdminRole.selectOption('viewer');
    await expect(page.getByRole('button', { name: 'ユーザーを加える' })).toBeDisabled();
    await expect(operatorRole).toBeDisabled();
    await second.goto('/#/users');
    const restoredAdmin = second.getByLabel('first-admin のロール');
    await expect(restoredAdmin).toBeEnabled();
    await restoredAdmin.selectOption('admin');
    await expect(second.getByLabel('operator02 のロール')).toBeEnabled();

    await page.reload();
    for (const tab of [page, second]) {
      await tab.getByRole('tab', { name: 'ロール' }).click();
      await expect(tab.getByRole('row', { name: /閲覧のみ/ }).getByRole('cell', { name: 'デフォルト', exact: true })).toBeVisible();
    }
    const operations = page.getByRole('row').filter({ has: page.getByRole('cell', { name: '運用', exact: true }) });
    await operations.getByRole('button', { name: 'デフォルトにする' }).click();
    await expect(operations.getByRole('cell', { name: 'デフォルト', exact: true })).toBeVisible();
    const maintenance = second.getByRole('row').filter({ has: second.getByRole('cell', { name: '保守', exact: true }) });
    await maintenance.getByRole('button', { name: 'デフォルトにする' }).click();
    await expect(maintenance.getByRole('cell', { name: 'デフォルト', exact: true })).toBeVisible();
    await page.reload();
    await page.getByRole('button', { name: 'ユーザーを加える' }).click();
    await dialog.getByLabel('ユーザー ID').fill('after-default-change');
    await dialog.getByRole('button', { name: 'ユーザーを加える' }).click();
    await dialog.getByRole('button', { name: '閉じる' }).click();
    await expect(page.getByLabel('after-default-change のロール')).toHaveValue('maintainer');

    // 削除の確認中に対象がユーザーに割り当てられた場合は、現在の割り当てを守る。
    const secondOperations = second.getByRole('row').filter({ has: second.getByRole('cell', { name: '運用', exact: true }) });
    await secondOperations.getByRole('button', { name: '消す' }).click();
    const assignment = page.getByLabel('after-default-change のロール');
    await assignment.selectOption('operator');
    await expect(assignment).toHaveValue('operator');
    await second.getByRole('alertdialog').getByRole('button', { name: 'ロールを消す' }).click();
    await expect(secondOperations.getByRole('button', { name: '消す' })).toBeDisabled();
    await expect(second.getByRole('alert')).toBeVisible();

    // 両者が確認画面を開き、同じ未使用ロールを順に削除する。
    await page.getByRole('tab', { name: 'ロール' }).click();
    for (const tab of [page, second]) {
      await tab.getByRole('row').filter({ has: tab.getByRole('cell', { name: '閲覧のみ', exact: true }) })
        .getByRole('button', { name: '消す' }).click();
    }
    for (const tab of [page, second]) {
      await tab.getByRole('alertdialog').getByRole('button', { name: 'ロールを消す' }).click();
      await expect(tab.getByRole('cell', { name: '閲覧のみ', exact: true })).toHaveCount(0);
      await expect(tab.getByRole('alert')).toHaveCount(0);
    }

    // 別々の管理者が同時に自分を降格させても、DB には必ず管理者が残る。
    const attempts = await Promise.all(([ [page, 'first-admin'], [second, 'operator02'] ] as const)
      .map(async ([tab, userId]) => {
        const form = await tab.request.get('/identity/user/session');
        const { requestToken } = await form.json();
        const response = await tab.request.post('/identity/user/users/role', {
          data: { userId, roleId: 'operator' }, headers: { 'X-FlowHub-CSRF': requestToken },
        });
        return ((await response.json()) as { result: string }).result;
      }));
    expect([...attempts].sort()).toEqual(['changed', 'lastAdministrator']);
    const directory = await second.request.get('/identity/user/users');
    const accounts: { role: string }[] = await directory.json();
    expect(accounts.filter(user => user.role === 'admin')).toHaveLength(1);
    const adminContext = attempts[0] === 'lastAdministrator' ? page.context() : other;
    await adminContext.storageState({ path: screenSessionFile });
  } finally {
    await other.close();
  }
});
