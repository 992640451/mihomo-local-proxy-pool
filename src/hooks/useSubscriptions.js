import { useCallback, useEffect, useState } from "react";
import { apiErrorMessage, apiFetch } from "../api.js";

export function useSubscriptions(refresh) {
  const [items, setItems] = useState([]),
    [mode, setMode] = useState("url"),
    [form, setForm] = useState({
      name: "",
      url: "",
      content: "",
      priority: 0,
      refreshIntervalSeconds: 3600,
    }),
    [busy, setBusy] = useState(""),
    [message, setMessage] = useState(""),
    [preview, setPreview] = useState(null),
    [editing, setEditing] = useState(null);
  const [imported, setImported] = useState(false);
  const [updated, setUpdated] = useState("");
  const hasInput = !!(mode === "url" ? form.url : form.content).trim();
  let index = 1;
  while (items.some((item) => item.name === "订阅 " + index)) index++;
  const suggestedName = "订阅 " + index;
  const load = useCallback(async () => {
    const response = await apiFetch("/subscriptions");
    const data = await response.json();
    if (!response.ok) throw new Error(apiErrorMessage(data, "订阅列表读取失败"));
    setItems(data.subscriptions || []);
  }, []);
  useEffect(() => {
    load().catch((error) => setMessage(error.message));
  }, [load]);
  const run = async (key, action) => {
    setBusy(key);
    setImported(false);
    setUpdated("");
    setMessage("");
    try {
      await action();
    } catch (error) {
      setMessage(error.message);
    } finally {
      await Promise.allSettled([load(), refresh()]);
      setBusy("");
    }
  };
  const request = async (path, options) => {
    const response = await apiFetch(path, options),
      data = response.status === 204 ? null : await response.json();
    if (!response.ok) throw new Error(apiErrorMessage(data));
    return data;
  };
  const body = () => ({
    name: form.name.trim() || suggestedName,
    priority: Number(form.priority),
    refreshIntervalSeconds: Number(form.refreshIntervalSeconds),
    ...(mode === "url" ? { url: form.url.trim() } : { content: form.content }),
  });
  const doPreview = () =>
    run("preview", async () =>
      setPreview(
        await request("/subscriptions/preview", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(body()),
        }),
      ),
    );
  const create = () =>
    run("create", async () => {
      await request("/subscriptions", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body()),
      });
      setImported(true);
      setForm({
        name: "",
        url: "",
        content: "",
        priority: 0,
        refreshIntervalSeconds: 3600,
      });
      setPreview(null);
    });
  const finishZiyoumao = (target) => run("ziyoumao", async () => {
    if (target) setUpdated(target.name);
    else {
      setImported(true);
      setForm({ name: "", url: "", content: "", priority: 0, refreshIntervalSeconds: 3600 });
    }
  });
  const openSettings = (item) =>
    setEditing({
      id: item.id,
      sourceType: item.sourceType,
      name: item.name,
      priority: item.priority || 0,
      enabled: item.enabled,
      refreshIntervalSeconds: item.refreshIntervalSeconds,
      url: "",
      maskedUrl: item.url,
    });
  const saveSettings = async (event) => {
    event.preventDefault();
    return run(`edit-${editing.id}`, async () => {
      const patch = {
        name: editing.name,
        priority: Number(editing.priority),
        enabled: editing.enabled,
        refreshIntervalSeconds: Number(editing.refreshIntervalSeconds),
      };
      if (editing.sourceType === "url" && editing.url.trim()) patch.url = editing.url.trim();
      await request(`/subscriptions/${editing.id}`, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(patch),
      });
      setEditing(null);
    });
  };
  const refreshAll = () => run("all", () => request("/subscriptions/refresh-all", { method: "POST" }));
  const refreshOne = (id) =>
    run("refresh-" + id, () => request("/subscriptions/" + id + "/refresh", { method: "POST" }));
  const remove = (id) => run("delete-" + id, () => request("/subscriptions/" + id, { method: "DELETE" }));

  return {
    imported,
    updated,
    finishZiyoumao,
    hasInput,
    suggestedName,
    items,
    mode,
    setMode,
    form,
    setForm,
    busy,
    message,
    preview,
    setPreview,
    editing,
    setEditing,
    doPreview,
    create,
    openSettings,
    saveSettings,
    refreshAll,
    refreshOne,
    remove,
  };
}
