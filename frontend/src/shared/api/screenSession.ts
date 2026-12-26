import { say } from '../i18n/language';
let onExpired: (() => void) | undefined;
let expired = false;
const deniedOperations = new EventTarget();

export function watchDeniedOperation(handler: () => void): () => void {
  deniedOperations.addEventListener('denied', handler);
  return () => deniedOperations.removeEventListener('denied', handler);
}

export function watchScreenSession(stopScreen: () => void): void {
  onExpired = stopScreen;
}

export function observeScreenStatus(status: number): void {
  if (status === 401) endScreenSession();
}

export function endScreenSession(): void {
  if (!expired && onExpired) {
    expired = true;
    onExpired();
  }
}

export async function screenFetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  if (expired) throw new Error(say({ ja: 'もう一度ログインしてください。', en: 'Please log in again.' }));
  const response = await fetch(input, init);
  observeScreenStatus(response.status);
  if (response.status === 403 && init?.method === 'POST') deniedOperations.dispatchEvent(new Event('denied'));
  return response;
}
