import { describe, expect, it } from 'vitest';
import { initialRoles, type Permission } from '../../features/auth/permissions';
import { shownTabs, TABS, tabActions } from './tabs';

const only = (...permissions: Permission[]) => new Set<Permission>(permissions);

describe('TABS（消耗品の構成のタブ）', () => {
  it('11 のタブを、画面に並べる順に持つ', () => {
    expect(TABS.map(([, label]) => label)).toEqual([
      '加工の種類',
      '消耗品の種類',
      'プレートの種類',
      '品種',
      '装置',
      'ステーション',
      '装置のワーク',
      'ローダー',
      'レシピ',
      'ワークのサイズ',
      'フレームの種類',
    ]);
  });
});

describe('shownTabs（画面に出すタブ）', () => {
  it('ワークの上位の役割を上位に任せていれば、レシピのタブだけを外す。任せていなければ、すべて出す', () => {
    expect(shownTabs(false)).toEqual(TABS);
    expect(shownTabs(true).map(([key]) => key)).toEqual(TABS.map(([key]) => key).filter((key) => key !== 'recipe'));
  });

  it('消耗品の上位の役割を上位に任せていれば（消耗品のスタンダード）、品種のタブを外す。ワークと消耗品の両方なら、両方を外す', () => {
    expect(shownTabs(false, true).map(([key]) => key)).toEqual(TABS.map(([key]) => key).filter((key) => key !== 'variety'));
    expect(shownTabs(true, true).map(([key]) => key)).toEqual(TABS.map(([key]) => key).filter((key) => key !== 'variety' && key !== 'recipe'));
  });
});

describe('tabActions（タブで、加える・変える・消すができるか）', () => {
  it('タブごとのパーミッションがあるものだけ、できる', () => {
    expect(tabActions('plate', only('plateTypeAdd', 'plateTypeDelete'))).toEqual({ canAdd: true, canEdit: false, canDelete: true, allowed: true });
  });

  it('タブにない操作（加工の種類を変える）は、パーミッションがあってもできない', () => {
    expect(tabActions('process', initialRoles.管理者)).toMatchObject({ canAdd: true, canEdit: false, canDelete: true });
  });

  it('どの操作もできなければ、許されていない', () => {
    expect(tabActions('device', only('plateTypeAdd')).allowed).toBe(false);
  });

  it('品種のタブは ID の対応の、ステーションのタブは選び方のパーミッションだけでも、許されている', () => {
    expect(tabActions('variety', only('arrivalRemove')).allowed).toBe(true);
    expect(tabActions('station', only('stationSelection')).allowed).toBe(true);
    expect(tabActions('device', only('arrivalAdd', 'stationSelection')).allowed).toBe(false);
  });
});
