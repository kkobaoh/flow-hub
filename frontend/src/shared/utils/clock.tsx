import { createContext, useContext, useEffect, useState } from 'react';

/** 今の時刻を答える時計。 */
export type Clock = () => Date;

/** 端末の時計。 */
export const deviceClock: Clock = () => new Date();

/**
 * 画面の時計。差し替えなければ、端末の時計を使う。
 * 「あと何分」のように、今の時刻から出す表示は、この時計で出す（テストと Storybook では、時計を差し替えて、時刻を決める）。
 */
export const ClockContext = createContext<Clock>(deviceClock);

/** 今の時刻。決めた間隔（既定は 1 秒）ごとに時計を読み直して、描き直す。 */
export function useNow(intervalMs = 1000): Date {
  const clock = useContext(ClockContext);
  const [now, setNow] = useState(clock);
  useEffect(() => {
    const timer = setInterval(() => setNow(clock()), intervalMs);
    return () => clearInterval(timer);
  }, [clock, intervalMs]);
  return now;
}
