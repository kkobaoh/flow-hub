import { act } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { render } from '../../testing/render';
import { currentLanguage, parseLocalizedText, say, sayEach, setLanguage, useLanguage } from './language';

describe('画面の言語', () => {
  afterEach(() => setLanguage('ja'));

  it('はじめは日本語で、変えると、その言語の文を出す', () => {
    const greeting = { ja: '停止中', en: 'Stopped' };
    expect([currentLanguage(), say(greeting)]).toEqual(['ja', '停止中']);

    setLanguage('en');

    expect([currentLanguage(), say(greeting)]).toEqual(['en', 'Stopped']);
  });

  it('変えると、html の lang も変える（読み上げとブラウザーの翻訳が、正しい言語で扱う）', () => {
    setLanguage('en');
    expect(document.documentElement.lang).toBe('en');
    setLanguage('ja');
    expect(document.documentElement.lang).toBe('ja');
  });

  it('useLanguage を使う部品は、言語が変わると描き直す', () => {
    function Sample() {
      return <p>{useLanguage()}</p>;
    }
    const host = render(<Sample />);
    expect(host.container.textContent).toBe('ja');
    act(() => setLanguage('en'));
    expect(host.container.textContent).toBe('en');
  });
});

describe('sayEach', () => {
  afterEach(() => setLanguage('ja'));

  it('ほかの表の行を組み込んでも、読むたびに、そのときの言語の文になる', () => {
    const base = sayEach([['a', { ja: 'あ', en: 'A' }]]);
    const all = sayEach([...base, ['b', { ja: 'い', en: 'B' }]]);

    setLanguage('en');

    expect(all.map(([, label]) => label)).toEqual(['A', 'B']);
  });

  it('読むたびに文を作るもの（get）は、覚えずに、読むたびに作る', () => {
    const table = sayEach({ plain: { ja: 'あ', en: 'A' }, get made() { return say({ ja: 'い', en: 'B' }); } });

    setLanguage('en');

    expect([table.plain, table.made]).toEqual(['A', 'B']);
  });

  it('読むたびに、そのときの言語の文になる（表の中の表と並びも。文でないものは、そのまま）', () => {
    const table = sayEach({ stopped: { ja: '停止中', en: 'Stopped' }, speed: 3, tabs: [['a', { ja: 'あ', en: 'A' }]] });
    expect(table.stopped).toBe('停止中');

    setLanguage('en');

    expect([table.stopped, table.speed, table.tabs.map(([key, label]) => `${key}:${label}`)]).toEqual(['Stopped', 3, ['a:A']]);
    expect(Object.entries(table)[0]).toEqual(['stopped', 'Stopped']);
  });
});

describe('parseLocalizedText', () => {
  it('両方の言語の文がそろっていれば、読む', () => {
    expect(parseLocalizedText({ ja: 'あ', en: 'a', extra: 1 }, '見出し')).toEqual({ ja: 'あ', en: 'a' });
  });

  it.each([[{ ja: 'あ' }], [{ ja: 'あ', en: null }], ['あ'], [null]])('そろっていなければ、例外にする（%o）', (value) => {
    expect(() => parseLocalizedText(value, '見出し')).toThrow();
  });
});
