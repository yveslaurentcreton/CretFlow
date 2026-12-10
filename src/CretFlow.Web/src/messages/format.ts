// Dates and times as the English UI shows them: "29 Dec 2026", "14:19".
const dateFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
const timeFormat = new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit' });
const dateTimeFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

const dayInMilliseconds = 24 * 60 * 60 * 1000;

// A date without a time, such as a secret's expiry date (yyyy-MM-dd).
export function formatDate(date: string): string {
  return dateFormat.format(new Date(`${date}T00:00:00Z`));
}

// The date of a moment, such as when a granted access ends.
export function formatMomentDate(moment: string): string {
  return dateFormat.format(new Date(moment));
}

// A moment: its time when it is today, else its date and time.
export function formatMoment(moment: string, now: Date = new Date()): string {
  const value = new Date(moment);
  return value.toDateString() === now.toDateString() ? timeFormat.format(value) : dateTimeFormat.format(value);
}

// Whole days from today (UTC) to a date, as the server counts them for the secret warning.
export function daysUntil(date: string, now: Date = new Date()): number {
  const today = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate());
  return Math.round((new Date(`${date}T00:00:00Z`).getTime() - today) / dayInMilliseconds);
}
