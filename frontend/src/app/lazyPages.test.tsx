import { act, Suspense } from 'react';
import { describe, expect, it } from 'vitest';
import { render } from '../testing/render';
import { DispatchPage } from './lazyPages';

describe('lazyPages', () => {
  it('画面は、開いたときに読み、読み終えるまで代わりのものを出す', async () => {
    const noMessage = () => Promise.resolve(null);
    const { container } = render(
      <Suspense fallback={<p>読み込んでいます</p>}>
        <DispatchPage transports={[]} permissions={new Set()} offline={false} onCancel={noMessage} onRetry={noMessage} onCancelInterrupted={noMessage} onRetryPermission={noMessage} onCancelHeld={noMessage} />
      </Suspense>,
    );
    expect(container.textContent).toBe('読み込んでいます');

    await act(async () => {
      await import('../pages/DispatchPage');
      await new Promise((resolve) => setTimeout(resolve, 0));
    });

    expect(container.querySelector('[role="tablist"][aria-label="搬送の段階"]')).not.toBeNull();
  });

  it('ワークの画面も、開いたときに読む（はじめに読む量を 500KB の内に収めるため）', async () => {
    const { WorksPage } = await import('./lazyPages');
    const { container } = render(
      <Suspense fallback={<p>読み込んでいます</p>}>
        <WorksPage works={[]} recipes={[]} sizes={[]} loaders={[]} devices={[]} screenDesignation="onScreen" workHostLinked={false} leftToHost={false} permissions={new Set()} offline={false} onOperate={() => Promise.resolve(null)} />
      </Suspense>,
    );
    expect(container.textContent).toBe('読み込んでいます');

    await act(async () => {
      await import('../pages/WorksPage');
      await new Promise((resolve) => setTimeout(resolve, 0));
    });

    expect(container.textContent).toContain('ワークはありません。');
  });
});
