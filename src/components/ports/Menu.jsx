import { useCallback, useRef, useState } from "react";
import { FloatingPanel } from "../FloatingPanel.jsx";

export function Menu({ label, icon, children }) {
  const [open, setOpen] = useState(false);
  const trigger = useRef(null);
  const close = useCallback(() => setOpen(false), []);
  return (
    <div
      className="row-menu"
      onKeyDown={(e) => {
        if (e.key === "Escape") {
          setOpen(false);
          trigger.current.focus({ preventScroll: true });
        }
      }}
    >
      <button
        ref={trigger}
        className="action-btn"
        aria-expanded={open}
        aria-label={label}
        title={label}
        onClick={() => setOpen(!open)}
      >
        {icon}
      </button>
      {open && (
        <FloatingPanel anchor={trigger.current} className="menu-list" onDismiss={close} onClick={close} focusFirst>
          {children}
        </FloatingPanel>
      )}
    </div>
  );
}
