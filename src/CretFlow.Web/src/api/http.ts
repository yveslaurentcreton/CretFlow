const antiforgeryCookie = 'XSRF-TOKEN';
const antiforgeryHeader = 'X-XSRF-TOKEN';

// The server hands out the anti-forgery token in a cookie when the session is checked; every state-changing
// request sends it back in a header.
export function sendJson(method: 'POST' | 'PUT' | 'PATCH' | 'DELETE', url: string, body?: unknown): Promise<Response> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  const token = readCookie(antiforgeryCookie);
  if (token !== undefined) {
    headers[antiforgeryHeader] = token;
  }

  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
  }

  return fetch(url, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
}

// The fields a validation problem (400) names, as the request named them.
export async function invalidFields(response: Response): Promise<string[]> {
  try {
    const problem = (await response.json()) as { errors?: Record<string, unknown> };
    return Object.keys(problem.errors ?? {});
  } catch {
    return [];
  }
}

function readCookie(name: string): string | undefined {
  const prefix = `${name}=`;
  const cookie = document.cookie.split('; ').find((part) => part.startsWith(prefix));
  return cookie === undefined ? undefined : decodeURIComponent(cookie.slice(prefix.length));
}
