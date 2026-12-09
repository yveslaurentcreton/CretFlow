import type { AnchorHTMLAttributes, MouseEvent } from 'react';
import { isInAppClick, navigate } from './router';

type LinkProps = AnchorHTMLAttributes<HTMLAnchorElement> & { href: string };

export function Link({ href, onClick, ...rest }: LinkProps) {
  const follow = (event: MouseEvent<HTMLAnchorElement>) => {
    onClick?.(event);
    if (!isInAppClick(event)) {
      return;
    }

    event.preventDefault();
    navigate(href);
  };

  return <a href={href} onClick={follow} {...rest} />;
}
