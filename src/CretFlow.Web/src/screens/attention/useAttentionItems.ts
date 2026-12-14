import { useCallback, useEffect, useRef, useState } from 'react';
import { attentionChangedEvent, listOpenAttentionItems, type AttentionItem } from '../../api/attention';
import type { ApiAnswer } from '../../api/connections';
import { usePolling } from '../flows/parts';

export type AttentionState = { kind: 'loading' } | { kind: 'loaded'; items: AttentionItem[]; at: number } | { kind: 'failed'; at: number };

// The open attention items: read when the screen opens, every 30 seconds while the page is visible, and again when a
// screen announces a change that may have raised or resolved one. A read that fails keeps the items read before.
export function useAttentionItems(onSessionEnded?: () => void): { state: AttentionState; reload: () => Promise<ApiAnswer<AttentionItem[]>> } {
  const [state, setState] = useState<AttentionState>({ kind: 'loading' });
  const mounted = useRef(true);
  const ended = useRef(onSessionEnded);
  useEffect(() => {
    ended.current = onSessionEnded;
  });

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const reload = useCallback(
    () =>
      listOpenAttentionItems().then((answer) => {
        if (!mounted.current) {
          return answer;
        }

        if (answer.kind === 'ok') {
          setState({ kind: 'loaded', items: answer.value, at: Date.now() });
        } else if (answer.kind === 'signed-out' && ended.current !== undefined) {
          ended.current();
        } else {
          setState((current) => (current.kind === 'loaded' ? { ...current, at: Date.now() } : { kind: 'failed', at: Date.now() }));
        }

        return answer;
      }),
    [],
  );

  useEffect(() => {
    void reload();
    const reread = () => void reload();
    window.addEventListener(attentionChangedEvent, reread);
    return () => window.removeEventListener(attentionChangedEvent, reread);
  }, [reload]);

  usePolling(reload, false, state.kind === 'loading' ? 'loading' : state.at, state.kind !== 'loading');

  return { state, reload };
}
