import type { ReactNode } from 'react';
import { Icon } from '../app/Icon';

// A screen's card for what is not there (yet): an icon, a heading when the page has none for it, a text, and a way on.
export function EmptyState({ title, body, children }: { title?: string; body: string; children?: ReactNode }) {
  return (
    <section className="empty">
      <span className="empty-icon">
        <Icon name="info" />
      </span>
      {title === undefined ? null : <h2>{title}</h2>}
      <p>{body}</p>
      {children}
    </section>
  );
}
