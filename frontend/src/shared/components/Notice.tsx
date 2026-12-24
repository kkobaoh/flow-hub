/** 操作を断られたわけなどの知らせ（赤い字）。なければ何も出さない。alert はすぐ読み上げ、status は手が空いたら読み上げる。 */
export function Notice({ text, role = 'alert' }: { readonly text: string | null | undefined; readonly role?: 'alert' | 'status' }) {
  return text === null || text === undefined || text === '' ? null : (
    <p role={role} className="m-0 text-sm font-bold text-attention">
      {text}
    </p>
  );
}
