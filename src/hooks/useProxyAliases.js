import { useEffect, useState } from "react";

const key = "ppm:aliases";

function readAliases() {
  try {
    const values = JSON.parse(localStorage.getItem(key)) || {};
    return Object.fromEntries(Object.entries(values).filter(([, name]) => typeof name === "string"));
  } catch {
    return {};
  }
}

export function useProxyAliases() {
  const [aliases, setAliases] = useState(readAliases);
  useEffect(() => {
    const sync = (event) => {
      if (event.key === key || event.key === null) setAliases(readAliases());
    };
    window.addEventListener("storage", sync);
    return () => window.removeEventListener("storage", sync);
  }, []);

  function saveAlias(port, name) {
    const next = readAliases();
    if (name?.trim()) next[port] = name.trim();
    else delete next[port];
    try {
      localStorage.setItem(key, JSON.stringify(next));
    } catch {
      return false;
    }
    setAliases(next);
    return true;
  }
  return { aliases, saveAlias };
}
