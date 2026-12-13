import { useEffect, useState } from 'react';
import { flowRouteFor, usePathname } from '../../app/router';
import { NotFound } from '../NotFound';
import { FlowList } from './FlowList';
import { FlowPage } from './FlowPage';
import { NewFlow } from './NewFlow';

// The flows section: /flows, /flows/new and /flows/{id}. Moving between them starts at the top of the page; the
// first screen of a visit keeps the focus where the browser put it, a later one takes it.
export function Flows({ onSessionEnded }: { onSessionEnded: () => void }) {
  const route = flowRouteFor(usePathname());
  const key = route.kind === 'flow' ? `flow-${route.id}` : route.kind;
  const [firstKey] = useState(key);

  useEffect(() => {
    document.querySelector('.content')?.scrollTo?.({ top: 0 });
  }, [key]);

  switch (route.kind) {
    case 'list':
      return <FlowList key={key} onSessionEnded={onSessionEnded} focusHeading={firstKey !== key} />;
    case 'new':
      return <NewFlow key={key} onSessionEnded={onSessionEnded} />;
    case 'flow':
      return <FlowPage key={key} flowId={route.id} onSessionEnded={onSessionEnded} />;
    default:
      return <NotFound />;
  }
}
