// Spreadsheet apps evaluate cells that start with these characters as formulas, so a
// hostile callsign like "=HYPERLINK(...)" could run when an exported CSV is opened.
const FORMULA_TRIGGER_PATTERN = /^[=+\-@\t\r]/

export function toCsvCell(value: string | number | boolean | null | undefined): string {
  if (value == null) {
    return '""'
  }

  if (typeof value === 'number' || typeof value === 'boolean') {
    return `"${String(value)}"`
  }

  const text = FORMULA_TRIGGER_PATTERN.test(value) ? `'${value}` : value
  return `"${text.replace(/"/g, '""')}"`
}

export function toCsv(rows: ReadonlyArray<ReadonlyArray<string | number | boolean | null | undefined>>): string {
  return rows.map((row) => row.map(toCsvCell).join(',')).join('\r\n')
}
