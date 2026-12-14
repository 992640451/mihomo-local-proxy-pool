import { createContext, useContext, useEffect, useState } from "react";
import { formatDuration } from "./ui.jsx";

const ClockContext = createContext(null);

// The shell passes stable children. Only time-dependent consumers tick.
export function Clock({ children }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  return <ClockContext.Provider value={now}>{children}</ClockContext.Provider>;
}

export function useNow() {
  return useContext(ClockContext) ?? Date.now();
}

export function ProcessUptime({ runtime }) {
  const now = useNow();
  const elapsed = Math.max(0, Math.floor((now - (runtime.receivedAt ?? now)) / 1000));
  return formatDuration((runtime.processUptimeSeconds || 0) + elapsed);
}
