import { describe, expect, it } from 'vitest';
import { PLACE_KINDS, PLACE_ONLY_KINDS, placeTargetName, readDesignation, readLocation, readPlaceOnly, readPriority, readWorkId } from './work';

const ready = (value: unknown) => ({ kind: 'ready', value });
const problem = (text: string) => ({ kind: 'problem', text });
const PRIORITY = problem('優先度は、1 以上の整数で入れてください（空なら順位なし）。');

describe('優先度', () => {
  it.each([['', null], ['  ', null], ['1', 1], [' 12 ', 12]])('「%s」は %s と読む', (text, value) => {
    expect(readPriority(text)).toEqual(ready(value));
  });
  it.each(['0', '-1', '1.5', '1e3', 'あ'])('「%s」は送れない', (text) => {
    expect(readPriority(text)).toEqual(PRIORITY);
  });
});

describe('入庫の指定', () => {
  it('レシピ、サイズ、優先度の順に、足りないものを知らせる', () => {
    expect(readDesignation('', '', 'x')).toEqual(problem('レシピを選んでください。'));
    expect(readDesignation('R1', '', 'x')).toEqual(problem('サイズを選んでください。'));
    expect(readDesignation('R1', 'S1', 'x')).toEqual(PRIORITY);
  });
  it('そろえば、指定を返す', () => {
    expect(readDesignation('R1', 'S1', '')).toEqual(ready({ recipe: 'R1', size: 'S1', priority: null }));
    expect(readDesignation('R1', 'S1', '2')).toEqual(ready({ recipe: 'R1', size: 'S1', priority: 2 }));
  });
});

describe('所在の手直し', () => {
  const [loader, processing, finished] = PLACE_KINDS;

  it('種類、相手、工程の数の順に、足りないものを知らせる', () => {
    expect(readLocation('', '', 'x', 3)).toEqual(problem('所在の種類を選んでください。'));
    expect(readLocation(loader, '', 'x', 3)).toEqual(problem('ローダーを選んでください。'));
    expect(readLocation(processing, '', 'x', 3)).toEqual(problem('装置を選んでください。'));
    expect(readLocation(processing, 'M1', 'x', 3)).toEqual(problem('終わった工程の数は、0 から 3 までの整数で入れてください。'));
  });
  it('終わった工程の数は、0 から全部の数まで', () => {
    expect(readLocation(loader, 'L1', '0', 3)).toEqual(ready({ place: { kind: 'loader', loader: 'L1' }, completedSteps: 0 }));
    expect(readLocation(loader, 'L1', ' 3 ', 3)).toEqual(ready({ place: { kind: 'loader', loader: 'L1' }, completedSteps: 3 }));
    expect(readLocation(loader, 'L1', '4', 3).kind).toBe('problem');
    expect(readLocation(loader, 'L1', '', 3).kind).toBe('problem');
  });
  it('装置の上は、加工の段階を分ける', () => {
    expect(readLocation(processing, 'M1', '1', 3)).toEqual(ready({ place: { kind: 'device', device: 'M1', phase: 'processing' }, completedSteps: 1 }));
    expect(readLocation(finished, 'M1', '1', 3)).toEqual(ready({ place: { kind: 'device', device: 'M1', phase: 'finished' }, completedSteps: 1 }));
  });
  it('上位と連携しているときは、所在だけを読む', () => {
    expect(readPlaceOnly('', '')).toEqual(problem('所在の種類を選んでください。'));
    expect(readPlaceOnly(PLACE_ONLY_KINDS[0], '')).toEqual(problem('ローダーを選んでください。'));
    expect(readPlaceOnly(PLACE_ONLY_KINDS[1], '')).toEqual(problem('装置を選んでください。'));
    expect(readPlaceOnly(PLACE_ONLY_KINDS[0], 'L1')).toEqual(ready({ kind: 'loader', serialNumber: 'L1' }));
    expect(readPlaceOnly(PLACE_ONLY_KINDS[1], 'M1')).toEqual(ready({ kind: 'device', serialNumber: 'M1' }));
  });
  it('続けて選ぶ相手の名前は、どちらの一覧でも同じ決まり', () => {
    expect(PLACE_KINDS.map(placeTargetName)).toEqual(['ローダー', '装置', '装置']);
    expect(PLACE_ONLY_KINDS.map(placeTargetName)).toEqual(['ローダー', '装置']);
  });
});

it('本当の ID は、前後の空白を除き、空と、もうある ID を断る', () => {
  expect(readWorkId('  ', ['W1'])).toEqual(problem('本当の ID を入れてください。'));
  expect(readWorkId(' W1 ', ['W1'])).toEqual(problem('W1 のワークが、もうあります。'));
  expect(readWorkId(' W2 ', ['W1'])).toEqual(ready('W2'));
});
