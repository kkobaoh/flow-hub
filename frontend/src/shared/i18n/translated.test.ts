import { parseSync } from 'vite';
import { describe, expect, it } from 'vitest';

/** 画面のソース（テスト、Storybook、見本のデータ、モックは除く）。 */
const sources = Object.entries(import.meta.glob<string>('/src/**/*.{ts,tsx}', { query: '?raw', import: 'default', eager: true })).filter(
  ([path]) => !/\.(test|stories)\.|^\/src\/(testing|app\/demo|app\/services\/mock)\/|^\/src\/main\.tsx$/.test(path),
);

interface Node {
  readonly type: string;
  readonly start: number;
  readonly [key: string]: unknown;
}

const isNode = (value: unknown): value is Node => typeof value === 'object' && value !== null && typeof (value as Node).type === 'string';
const nameOf = (value: unknown): string => (isNode(value) && typeof value.name === 'string' ? value.name : '');

/** 構文の木を、上から順に見る。visit が false を返したら、その中は見ない。 */
function walk(node: Node, visit: (node: Node) => boolean): void {
  if (!visit(node)) return;
  for (const value of Object.values(node)) {
    for (const child of Array.isArray(value) ? value : [value]) {
      if (isNode(child)) walk(child, visit);
    }
  }
}

/** ソースの中から、find が見つけたものを「場所：中身」で並べる。 */
function found(find: (program: Node, report: (node: Node) => void) => void): string[] {
  return sources.flatMap(([path, source]) => {
    const lines: string[] = [];
    find(parseSync(path, source).program as unknown as Node, (node) => {
      const before = source.slice(0, node.start).split('\n').length;
      lines.push(`${path}:${before} ${source.slice(node.start, node.start + 60).trim()}`);
    });
    return lines;
  });
}

const JAPANESE = /[ぁ-んァ-ヶ一-龠（）、。・：「」〜]/;

describe('画面の文の言語', () => {
  it('部品（.tsx）に、英語を付けていない日本語の文がない（say か sayEach で、2つの言語を並べて書く。かっこや区切りは noted・labeled・together・listSeparator）', () => {
    const missing = found((program, report) => {
      walk(program, (node) => {
        if (node.type === 'ThrowStatement') return false; // 作りの誤り（画面には出さない）
        if (node.type === 'ObjectExpression') {
          const keys = (node.properties as Node[]).map((p) => nameOf(p.key));
          if (keys.includes('ja') && keys.includes('en')) return false;
        }
        const text = node.type === 'Literal' || node.type === 'JSXText' ? node.value : node.type === 'TemplateElement' ? (node.value as { raw: string }).raw : '';
        if (typeof text === 'string' && JAPANESE.test(text)) report(node);
        return true;
      });
    }).filter((line) => /^\S+\.tsx:/.test(line));

    expect(missing).toEqual([]);
  });

  it('ファイルを読み込むときに、文を決めていない（言語を変えても、前の言語のまま残るため）', () => {
    const fixed = found((program, report) => {
      walk(program, (node) => {
        if (/Function|MethodDefinition/.test(node.type) || node.type === 'ClassBody') return false;
        if (node.type === 'CallExpression' && ['say', 'listSeparator', 'currentLanguage'].includes(nameOf(node.callee))) report(node);
        return true;
      });
    });

    expect(fixed).toEqual([]);
  });
});
