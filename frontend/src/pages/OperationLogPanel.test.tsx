import { act } from 'react';
import { expect, it, vi } from 'vitest';
import type { OperationEntry, OperationFilter, OperationPage } from '../features/user-management/api/operationLog';
import { click, render } from '../testing/render';
import { OperationLogPanel } from './OperationLogPanel';

const entry = (id: number, changes: Partial<OperationEntry> = {}): OperationEntry => ({
  id, at: new Date(2026, 11, 22, 9, 5), user: 'sato', operation: 'ワークの仮の ID を直す', target: 'TMP-000001', detail: '{"id":"W-9"}', succeeded: true, result: 'saved', ...changes,
});

const buttonOf = (container: HTMLElement, label: string) => [...container.querySelectorAll('button')].find((b) => b.textContent === label)!;

it('新しい順に出し、断られた操作はわけを出し、続きを足して読む', async () => {
  const load = vi.fn<(filter: OperationFilter, signal: AbortSignal, before?: number) => Promise<OperationPage>>()
    .mockResolvedValueOnce({ entries: [entry(9), entry(8, { succeeded: false, result: 'notFound' })], hasMore: true })
    .mockResolvedValueOnce({ entries: [entry(3, { user: 'suzuki' })], hasMore: false });
  const { container } = render(<OperationLogPanel load={load} />);
  await act(async () => {});
  expect(container.querySelectorAll('tbody tr')).toHaveLength(2);
  expect(container.textContent).toContain('2026/12/22 09:05');
  expect(container.textContent).toContain('できなかった（見つからない）');

  click(buttonOf(container, '続きを見る'));
  await act(async () => {});
  expect(load.mock.calls[1]![2]).toBe(8);
  expect(container.querySelectorAll('tbody tr')).toHaveLength(3);
  expect(buttonOf(container, '続きを見る')).toBeUndefined();
});

it('記録がなければ、そう出す', async () => {
  const { container } = render(<OperationLogPanel load={async () => ({ entries: [], hasMore: false })} />);
  await act(async () => {});
  expect(container.textContent).toContain('当てはまる記録はありません。');
});

it('読めなければわけを出し、読めた分は残す', async () => {
  const load = vi.fn().mockResolvedValueOnce({ entries: [entry(9)], hasMore: true }).mockRejectedValueOnce(new Error('操作の記録を読み込めませんでした。'));
  const { container } = render(<OperationLogPanel load={load} />);
  await act(async () => {});
  click(buttonOf(container, '続きを見る'));
  await act(async () => {});
  expect(container.querySelector('[role=alert]')?.textContent).toBe('操作の記録を読み込めませんでした。');
  expect(container.querySelectorAll('tbody tr')).toHaveLength(1);
});
