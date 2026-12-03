const HTML_ESCAPES: Record<string, string> = {
  '&': '&amp;',
  '<': '&lt;',
  '>': '&gt;',
  '"': '&quot;',
  "'": '&#39;',
}

/**
 * Escapes a value for use in HTML text or a quoted attribute. Leaflet popups and
 * divIcons take HTML strings, and much of what they show (callsigns, Remote ID serials,
 * sonde serials, dump1090 fields) comes from radio or network sources an attacker controls.
 */
export function escapeHtml(value: unknown): string {
  return String(value ?? '').replace(/[&<>"']/g, (character) => HTML_ESCAPES[character])
}
