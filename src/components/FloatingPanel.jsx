import { useLayoutEffect, useRef } from "react";
import { createPortal } from "react-dom";

const margin = 10;
const gap = 7;

// Escape scroll containers without leaving a modal dialog's focus boundary.
export function FloatingPanel({ anchor, onDismiss, children, className, focusFirst, ...props }) {
  const panel = useRef(null);
  useLayoutEffect(() => {
    const menu = panel.current;
    function position() {
      const rect = anchor.getBoundingClientRect();
      const viewport = window.visualViewport;
      const width = viewport?.width ?? document.documentElement.clientWidth;
      const height = viewport?.height ?? window.innerHeight;
      const left = viewport?.offsetLeft ?? 0;
      const top = viewport?.offsetTop ?? 0;
      const below = top + height - rect.bottom - margin - gap;
      const above = rect.top - top - margin - gap;
      const style = menu.style;
      style.minWidth = Math.min(Math.max(rect.width, 192), width - 2 * margin) + "px";
      style.maxWidth = Math.min(Math.max(rect.width, 360), width - 2 * margin) + "px";
      const flip = below < Math.min(menu.scrollHeight + 2, 320) && above > below;
      style.maxHeight = Math.min(320, Math.max(0, flip ? above : below)) + "px";
      const x = Math.min(rect.left, left + width - margin - menu.offsetWidth);
      style.left = Math.max(left + margin, x) + "px";
      style.top = (flip ? rect.top - gap - menu.offsetHeight : rect.bottom + gap) + "px";
    }
    const dismissOutside = (event) => {
      if (!anchor.contains(event.target) && !menu.contains(event.target)) onDismiss();
    };
    const onScroll = (event) => {
      if (!menu.contains(event.target)) position();
    };
    const visibility = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) onDismiss();
    });
    visibility.observe(anchor);
    const observer = new ResizeObserver(position);
    observer.observe(anchor);
    observer.observe(menu);
    position();
    if (focusFirst) menu.querySelector("button:enabled")?.focus({ preventScroll: true });
    document.addEventListener("pointerdown", dismissOutside, true);
    document.addEventListener("focusin", dismissOutside);
    document.addEventListener("scroll", onScroll, true);
    window.addEventListener("resize", position);
    window.visualViewport?.addEventListener("resize", position);
    window.visualViewport?.addEventListener("scroll", position);
    return () => {
      observer.disconnect();
      visibility.disconnect();
      document.removeEventListener("pointerdown", dismissOutside, true);
      document.removeEventListener("focusin", dismissOutside);
      document.removeEventListener("scroll", onScroll, true);
      window.removeEventListener("resize", position);
      window.visualViewport?.removeEventListener("resize", position);
      window.visualViewport?.removeEventListener("scroll", position);
    };
  }, [anchor, onDismiss, focusFirst]);

  return createPortal(
    <div {...props} ref={panel} className={"floating-panel " + className}>{children}</div>,
    anchor.closest("dialog") || document.body,
  );
}
