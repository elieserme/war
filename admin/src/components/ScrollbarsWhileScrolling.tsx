import { useEffect } from "react";

import { GlobalStyles } from "@mui/material";

/**
 * The areas whose scrollbar shows only while they scroll: the sider, the grids, and any
 * element marked with data-scroll-hint (the board of the service orders).
 */
const SCROLLERS =
  ".MuiDrawer-paper, .MuiDrawer-paper *, .MuiDataGrid-scrollbar, .MuiDataGrid-virtualScroller, .MuiTableContainer-root, [data-scroll-hint]";
const DELAY = 900;

/**
 * The scrollbar of the sider and of the grids shows only while they scroll, as in the
 * frontend: one listener of the document (scroll does not bubble, so in the capture phase)
 * marks the element that scrolls with data-scrolling for a moment; the CSS keeps a thin
 * scrollbar, transparent otherwise.
 */
export const ScrollbarsWhileScrolling = () => {
  useEffect(() => {
    const timers = new WeakMap<Element, number>();
    const onScroll = (event: Event) => {
      const element = event.target;
      if (!(element instanceof Element)) return;
      element.setAttribute("data-scrolling", "");
      window.clearTimeout(timers.get(element));
      timers.set(element, window.setTimeout(() => element.removeAttribute("data-scrolling"), DELAY));
    };
    document.addEventListener("scroll", onScroll, { capture: true, passive: true });
    return () => document.removeEventListener("scroll", onScroll, { capture: true });
  }, []);

  return (
    <GlobalStyles
      styles={{
        [SCROLLERS]: {
          scrollbarWidth: "thin",
          scrollbarColor: "transparent transparent",
          transition: "scrollbar-color 0.3s",
        },
        [`:is(${SCROLLERS})[data-scrolling]`]: {
          // The text color of the scheme (the CSS variable of MUI: light or dark)
          scrollbarColor: "color-mix(in oklab, var(--mui-palette-text-primary) 25%, transparent) transparent",
        },
      }}
    />
  );
};
