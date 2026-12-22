// 文書（git で管理している .md）の Mermaid の図が描けるかを、ブラウザー（Playwright の Chromium）で描いて確かめる。
// 使い方：npm run docs:diagrams（1つでも描けなければ、終了コード 1）
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from '@playwright/test';

const frontend = join(dirname(fileURLToPath(import.meta.url)), '..');
const root = join(frontend, '..');
const mermaidJs = join(frontend, 'node_modules', 'mermaid', 'dist', 'mermaid.min.js');

const files = execFileSync('git', ['ls-files', '-z', '--', '*.md'], { cwd: root, encoding: 'utf8' })
  .split('\0')
  .filter((file) => file.length > 0);

// Chromium の場所を変えられる（PLAYWRIGHT_CHROMIUM_PATH。playwright.config.ts と同じ）
const chromiumPath = process.env.PLAYWRIGHT_CHROMIUM_PATH;
const browser = await chromium.launch(chromiumPath ? { executablePath: chromiumPath } : {});
try {
  const page = await browser.newPage();
  await page.setContent('<html><body></body></html>');
  await page.addScriptTag({ path: mermaidJs });
  await page.evaluate(() => window.mermaid.initialize({ startOnLoad: false }));

  let count = 0;
  const failures = [];
  for (const file of files) {
    const text = readFileSync(join(root, file), 'utf8');
    const blocks = [...text.matchAll(/```mermaid\r?\n([\s\S]*?)```/g)].map((match) => match[1]);
    for (const [index, code] of blocks.entries()) {
      count++;
      const error = await page.evaluate(
        async ([diagram, id]) => {
          try {
            await window.mermaid.render(id, diagram);
            return null;
          } catch (e) {
            return String(e?.message ?? e);
          }
        },
        [code, `diagram${count}`],
      );
      if (error !== null) {
        failures.push(`${file} の ${index + 1} 番目の図：${error.split('\n').slice(0, 3).join(' / ')}`);
      }
    }
  }

  for (const failure of failures) {
    console.log(`描けない：${failure}`);
  }
  console.log(`${files.length} ファイルの ${count} の図を確かめ、${failures.length} が描けなかった。`);
  process.exitCode = failures.length > 0 ? 1 : 0;
} finally {
  await browser.close();
}
