import { Children, useCallback, useId, useLayoutEffect, useRef, useState } from "react";
import { CaretDown, Check } from "@phosphor-icons/react";
import { FloatingPanel } from "./FloatingPanel.jsx";
import { RegionFlag } from "./RegionFlag.jsx";

// Keep the existing option API, including implicit values and numeric port IDs.
function readOption({ props }) {
  const label = Children.toArray(props.children).join("");
  return { label, value: String(props.value ?? label), disabled: !!props.disabled, region: props["data-region"] };
}

export function Select({ value, onChange, children, ariaLabel, disabled, icon: Leading, icons }) {
  const options = Children.toArray(children).filter(child => child.type === "option").map(readOption);
  const selected = options.findIndex(item => item.value === String(value));
  const current = options[selected] ?? options[0];
  const trigger = useRef(null);
  const listId = useId();
  const [highlight, setHighlight] = useState(null);
  const close = useCallback(() => setHighlight(null), []);
  const enabled = options.map((item, i) => item.disabled ? -1 : i).filter(i => i >= 0);
  const open = highlight !== null && !disabled && enabled.length > 0;
  const initial = enabled.includes(selected) ? selected : enabled[0];
  const active = enabled.includes(highlight) ? highlight : initial;
  const activeId = listId + "-" + active;
  const Icon = icons?.[current?.value] ?? Leading;
  const search = useRef({ text: "", at: 0 });

  useLayoutEffect(() => {
    if (!open) {
      if (highlight !== null) close();
      return;
    }
    const row = document.getElementById(activeId);
    if (!row) return;
    const list = row.parentElement;
    if (row.offsetTop < list.scrollTop) list.scrollTop = row.offsetTop - 6;
    else if (row.offsetTop + row.offsetHeight > list.scrollTop + list.clientHeight) {
      list.scrollTop = row.offsetTop + row.offsetHeight - list.clientHeight + 6;
    }
  }, [activeId, open, highlight, close]);

  function choose(index) {
    const item = options[index];
    if (!item || item.disabled) return;
    close();
    trigger.current.focus({ preventScroll: true });
    if (item.value !== String(value)) onChange(item.value);
  }

  function navigate(event) {
    const { key } = event;
    if (key === "Tab") return close();
    if (!enabled.length || event.ctrlKey || event.metaKey || event.isComposing) return;
    if (key === "Escape" && open) {
      close();
      event.stopPropagation();
    } else if (key === "Enter" || key === " ") {
      if (open) choose(active);
      else setHighlight(active);
    } else if (key === "Home" || key === "End") {
      setHighlight(key === "Home" ? enabled[0] : enabled.at(-1));
    } else if (key === "ArrowDown" || key === "ArrowUp") {
      const delta = key === "ArrowDown" ? 1 : -1;
      const next = (enabled.indexOf(active) + delta + enabled.length) % enabled.length;
      setHighlight(open ? enabled[next] : active);
    } else if (key.length === 1) {
      const now = Date.now();
      const prefix = now - search.current.at < 600 ? search.current.text : "";
      search.current = { text: prefix + key.toLowerCase(), at: now };
      const match = enabled.find(i => options[i].label.toLowerCase().startsWith(search.current.text));
      if (match !== undefined) setHighlight(match);
    } else return;
    event.preventDefault();
  }

  return (
    <span className="select-wrap">
      <button type="button" ref={trigger} className="select-trigger" role="combobox"
        aria-label={ariaLabel} aria-haspopup="listbox" aria-expanded={open}
        aria-controls={open ? listId : undefined} aria-activedescendant={open ? activeId : undefined}
        disabled={disabled || !enabled.length} title={current?.label} onKeyDown={navigate}
        onClick={() => open ? close() : setHighlight(active)}>
        {Icon && <Icon size={17} aria-hidden="true" />}
        {current?.region && <RegionFlag code={current.region} />}
        <span>{current?.label}</span>
        <CaretDown size={13} weight="bold" aria-hidden="true" />
      </button>
      {open && (
        <FloatingPanel anchor={trigger.current} onDismiss={close} className="select-options"
          id={listId} role="listbox" aria-label={ariaLabel} onMouseDown={e => e.preventDefault()}>
          {options.map((item, i) => {
            const Symbol = icons?.[item.value];
            return (
              <div key={i} id={listId + "-" + i} role="option" className="select-option"
                aria-selected={i === selected} aria-disabled={item.disabled} data-active={i === active}
                onClick={() => choose(i)}>
                {Symbol && <Symbol size={17} aria-hidden="true" />}
                {item.region && <RegionFlag code={item.region} />}
                <span>{item.label}</span>
                {i === selected && <Check size={16} weight="bold" aria-hidden="true" />}
              </div>
            );
          })}
        </FloatingPanel>
      )}
    </span>
  );
}
