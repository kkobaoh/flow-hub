import { expect, test } from '@playwright/test';

// 右の欄は幅が 320px と狭いので、入力欄とボタンを横に並べると、はみ出して重なることがあった（2026-12-24）。jsdom では幅がわからないので、ブラウザーで確かめる
for (const width of [390, 1024, 1280]) {
  test(`マップの編集の、選んだパネルの欄は、入力欄もボタンも枠からはみ出さず重ならない（幅 ${width}px）`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto('/#/mapEdit');
    const side = page.locator('aside[aria-labelledby="prop-title"]');
    const panels = page.locator('[data-edit-panel]');
    await expect(panels.first()).toBeVisible();

    const ids = await panels.evaluateAll((all) => all.map((p) => p.getAttribute('data-edit-panel')!));
    for (const id of ids) {
      await page.locator(`[data-edit-panel="${id}"]`).dispatchEvent('click');
      await expect(side.locator('#prop-title')).toContainText(id);
      const wrong = await side.evaluate((aside) => {
        const frame = aside.getBoundingClientRect();
        const controls = [...aside.querySelectorAll('input, select, button')].map((c) => ({ name: c.getAttribute('aria-label') ?? c.textContent ?? '', box: c.getBoundingClientRect() }));
        const outside = controls.filter((c) => c.box.right > frame.right || c.box.left < frame.left).map((c) => `はみ出し：${c.name}`);
        const overlapped = controls.flatMap((a, i) =>
          controls
            .slice(i + 1)
            .filter((b) => a.box.left < b.box.right - 0.5 && b.box.left < a.box.right - 0.5 && a.box.top < b.box.bottom - 0.5 && b.box.top < a.box.bottom - 0.5)
            .map((b) => `重なり：${a.name} と ${b.name}`),
        );
        return [...outside, ...overlapped];
      });
      expect(wrong, id).toEqual([]);
    }
  });
}
