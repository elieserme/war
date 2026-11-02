import { useCallback, useEffect, useRef, useState } from 'react';

/**
 * Whether an area is scrolling now: true on each scroll event, false `delay` ms after the
 * last one. With the scrollbar-on-scroll utility, the scrollbar shows only while scrolling.
 */
export function useScrolling(delay = 900) {
  const [scrolling, setScrolling] = useState(false);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const onScroll = useCallback(() => {
    setScrolling(true);
    clearTimeout(timer.current);
    timer.current = setTimeout(() => setScrolling(false), delay);
  }, [delay]);
  useEffect(() => () => clearTimeout(timer.current), []);
  return { onScroll, 'data-scrolling': scrolling ? '' : undefined };
}
