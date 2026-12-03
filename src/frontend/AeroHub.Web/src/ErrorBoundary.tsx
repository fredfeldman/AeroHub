import { Component, type ErrorInfo, type ReactNode } from 'react'

type ErrorBoundaryState = { error: Error | null }

/**
 * Keeps one bad payload from blanking the whole operator console: a render error
 * shows a recoverable message instead of an empty page.
 */
export class ErrorBoundary extends Component<{ children: ReactNode }, ErrorBoundaryState> {
  state: ErrorBoundaryState = { error: null }

  static getDerivedStateFromError(error: Error): ErrorBoundaryState {
    return { error }
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('AeroHub UI error', error, info.componentStack)
  }

  render() {
    if (this.state.error) {
      return (
        <main role="alert" style={{ padding: '2rem', fontFamily: 'system-ui, sans-serif' }}>
          <h1>AeroHub hit a display error</h1>
          <p>The backend is unaffected. Details are in the browser console.</p>
          <pre style={{ whiteSpace: 'pre-wrap' }}>{this.state.error.message}</pre>
          <button type="button" onClick={() => this.setState({ error: null })}>
            Try again
          </button>{' '}
          <button type="button" onClick={() => window.location.reload()}>
            Reload page
          </button>
        </main>
      )
    }

    return this.props.children
  }
}
