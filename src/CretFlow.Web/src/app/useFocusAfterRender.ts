import { useCallback, useEffect, useState } from 'react';

type FocusRequest = { target: () => HTMLElement | null | undefined };

// Returns a function that moves the focus to the element `target` finds, once React has rendered the state that was
// set together with the request, and not at the next frame: a frame can come before that render, while the page still
// shows the state before, whose controls are about to go or are still hidden.
export function useFocusAfterRender(): (target: () => HTMLElement | null | undefined) => void {
  const [request, setRequest] = useState<FocusRequest | null>(null);
  useEffect(() => {
    request?.target()?.focus();
  }, [request]);

  // Each request is a new object, so asking twice for the same element moves the focus twice.
  return useCallback((target: () => HTMLElement | null | undefined) => setRequest({ target }), []);
}
