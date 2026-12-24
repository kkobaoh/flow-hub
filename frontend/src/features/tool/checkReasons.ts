/** 要確認になったわけ（サーバーの言葉）。文は、出すところごとに決める（在庫の一覧は inside.ts、これまでの動きは consumableHistory.ts）。 */
export const CHECK_REASONS = ['unregisteredId', 'foundAfterLost', 'idMismatch', 'unhandledKind', 'returnedAfterDiscard'] as const;
export type CheckReason = (typeof CHECK_REASONS)[number];
