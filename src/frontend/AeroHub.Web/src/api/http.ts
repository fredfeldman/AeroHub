/**
 * Builds an API path, URL-encoding every interpolated value so an ID containing `/`, `?` or
 * `#` can't change which endpoint is called. Usage: apiPath`/api/feeders/${feederId}/stop`.
 */
export function apiPath(strings: TemplateStringsArray, ...values: Array<string | number | boolean>): string {
  return strings.reduce((path, part, index) => path + part + (index < values.length ? encodeURIComponent(String(values[index])) : ''), '')
}

/** GETs JSON. Resolves to null for a non-2xx response; network errors and aborts still throw. */
export async function getJson<T>(path: string, signal?: AbortSignal): Promise<T | null> {
  const response = await fetch(path, { signal })
  return response.ok ? ((await response.json()) as T) : null
}

/** GETs JSON and throws when the response isn't 2xx. */
export async function requireJson<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch(path, { signal })

  if (!response.ok) {
    throw new Error(`${path} failed with ${response.status}`)
  }

  return (await response.json()) as T
}

/** Sends a POST (or PUT) with an optional JSON body and returns the raw response. */
export function send(path: string, body?: unknown, method: 'POST' | 'PUT' = 'POST'): Promise<Response> {
  return fetch(path, body === undefined
    ? { method }
    : { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
}
