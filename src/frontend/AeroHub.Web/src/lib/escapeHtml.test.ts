import { describe, expect, it } from 'vitest'
import { escapeHtml } from './escapeHtml.ts'

describe('escapeHtml', () => {
  it('escapes every HTML-significant character', () => {
    expect(escapeHtml(`<img src=x onerror="alert('1')">&`)).toBe('&lt;img src=x onerror=&quot;alert(&#39;1&#39;)&quot;&gt;&amp;')
  })

  it('renders null and undefined as empty text', () => {
    expect(escapeHtml(null)).toBe('')
    expect(escapeHtml(undefined)).toBe('')
  })

  it('stringifies numbers unchanged', () => {
    expect(escapeHtml(36000)).toBe('36000')
  })
})
