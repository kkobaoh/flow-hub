/** 操作を押せないわけなどを、一覧の上に太い字で出す。なければ何も出さない。 */
export function BlockedNote({ text }: { readonly text: string | null }) {
  return text === null ? null : <p className="m-0 text-sm font-bold">{text}</p>;
}

/** 操作を断られたわけなどの知らせ（赤い字）。なければ何も出さない。alert はすぐ読み上げ、status は手が空いたら読み上げる。 */
export function Notice({ text, role = 'alert' }: { readonly text: string | null | undefined; readonly role?: 'alert' | 'status' }) {
  return text === null || text === undefined || text === '' ? null : (
    <p role={role} className="m-0 text-sm font-bold text-attention">
      {text}
    </p>
  );
}
