import en from './en.json';

export type MessageKey = keyof typeof en;

const placeholder = /\{(\w+)\}/g;

// Every user-visible text comes from the catalogue; `values` fill its {placeholders}.
export function t(key: MessageKey, values: Record<string, string | number> = {}): string {
  return en[key].replace(placeholder, (match, name: string) => (name in values ? String(values[name]) : match));
}
