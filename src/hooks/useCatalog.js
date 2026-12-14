import { useCallback, useEffect, useRef, useState } from "react";
import { apiFetch } from "../api.js";

export function useCatalog() {
  const [state, setState] = useState({
    loading: true,
    catalog: null,
    runtime: null,
    error: "",
  });
  const pending = useRef(null);
  const refresh = useCallback(async () => {
    pending.current?.abort();
    const controller = new AbortController();
    pending.current = controller;
    const { signal } = controller;
    setState((current) => ({ ...current, loading: true, error: "" }));
    try {
      const [catalogResponse, runtimeResponse] = await Promise.all([
        apiFetch("/subscriptions/catalog", { signal }),
        apiFetch("/runtime", { signal }),
      ]);
      if (!catalogResponse.ok || !runtimeResponse.ok) throw new Error("后端接口返回异常");
      const [catalog, runtime] = await Promise.all([catalogResponse.json(), runtimeResponse.json()]);
      if (signal.aborted) return;
      setState({ loading: false, catalog, runtime: { ...runtime, receivedAt: Date.now() }, error: "" });
    } catch (error) {
      if (signal.aborted) return;
      setState((current) => ({ ...current, loading: false, error: error.message }));
    }
  }, []);
  useEffect(() => {
    refresh();
    return () => pending.current?.abort();
  }, [refresh]);
  return { ...state, refresh };
}
