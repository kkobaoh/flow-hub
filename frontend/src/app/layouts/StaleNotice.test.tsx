import { describe, expect, it } from 'vitest';
import { render } from '../../testing/render';
import { StaleNotice } from './StaleNotice';

describe('StaleNotice（最新ではないことの知らせ）', () => {
  it('使えなかった様子の種類を出す', () => {
    const { container } = render(<StaleNotice kinds={['agvs', 'transports']} />);

    expect(container.querySelector('[role="alert"]')?.textContent).toBe('AGV、搬送の一覧 の様子を読めなかったので、表示は最新ではありません。読み込み直してください。');
  });

  it('どれもなければ何も出さない', () => {
    const { container } = render(<StaleNotice kinds={[]} />);

    expect(container.textContent).toBe('');
  });
});
