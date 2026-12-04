export type LatestResult<T> = { current: true; value: T } | { current: false }

/**
 * Runs requests where only the most recent one counts, such as one per slider step: a response
 * (or failure) that arrives after a newer request was started is dropped, so an older reply
 * can't overwrite a newer setting.
 */
export function createLatestRequest() {
  let generation = 0

  return async function run<T>(request: () => Promise<T>): Promise<LatestResult<T>> {
    const mine = ++generation

    try {
      const value = await request()
      return mine === generation ? { current: true, value } : { current: false }
    } catch (error) {
      if (mine === generation) {
        throw error
      }

      return { current: false }
    }
  }
}
