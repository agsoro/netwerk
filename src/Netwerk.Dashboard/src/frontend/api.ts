const API_BASE = '/ntwk/api';

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${API_BASE}${path}`, {
    headers: {
      'Content-Type': 'application/json',
      ...(init?.headers ?? {})
    },
    ...init
  });

  if (!res.ok) {
    let msg = `HTTP ${res.status}`;
    try {
      const body = await res.json();
      if (Array.isArray(body?.errors) && body.errors.length > 0) {
        msg = body.errors
          .map((e: unknown) => (typeof e === 'string' ? e : String(e)))
          .filter(Boolean)
          .join('; ');
      } else if (body?.errors && typeof body.errors === 'object') {
        const flat = Object.values(body.errors as Record<string, unknown>)
          .flatMap((v) => (Array.isArray(v) ? v : [v]))
          .map((e) => (typeof e === 'string' ? e : String(e)))
          .filter(Boolean);
        if (flat.length > 0) msg = flat.join('; ');
      } else {
        msg = body?.error ?? body?.message ?? body?.detail ?? body?.title ?? msg;
      }
    } catch {
      // ignore non-json error
    }
    throw new Error(msg);
  }

  return res.json() as Promise<T>;
}

export const api = {
  get: <T>(path: string) => request<T>(path),
  post: <T>(path: string, body?: unknown) =>
    request<T>(path, { method: 'POST', body: body !== undefined ? JSON.stringify(body) : undefined }),
  put: <T>(path: string, body: unknown) =>
    request<T>(path, { method: 'PUT', body: JSON.stringify(body) }),
  del: <T>(path: string) => request<T>(path, { method: 'DELETE' })
};
