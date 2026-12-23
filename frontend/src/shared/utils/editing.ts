import { createContext, useContext, useEffect, useMemo, useState } from 'react';

/** 編集中のもの（まだ保存していない入力）があることを、画面の入り口に知らせる口。 */
export interface EditingRegistry {
  /** 編集を始めた。終えたとき（保存した、やめた、閉じた）に、返した関数を呼ぶ。 */
  begin(): () => void;
}

/** 画面の入り口が値を入れる。入れないとき（部品だけを出すテストなど）は、だれにも知らせない。 */
export const EditingContext = createContext<EditingRegistry>({ begin: () => () => {} });

/** この部品が編集中か（active）を知らせる。編集中は、パーミッションが変わっても、確かめずに画面を作り直さない。 */
export function useEditing(active = true): void {
  const registry = useContext(EditingContext);
  useEffect(() => (active ? registry.begin() : undefined), [registry, active]);
}

/** 編集中のものを数える（画面の入り口が使う）。返すのは、知らせてもらう口と、編集中のものがあるか。 */
export function useEditingRegistry(): readonly [EditingRegistry, boolean] {
  const [count, setCount] = useState(0);
  const registry = useMemo<EditingRegistry>(
    () => ({
      begin() {
        setCount((n) => n + 1);
        return () => setCount((n) => n - 1);
      },
    }),
    [],
  );
  return [registry, count > 0];
}
