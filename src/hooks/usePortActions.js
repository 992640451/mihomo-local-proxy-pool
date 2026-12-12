import { useState } from "react";
import { apiErrorMessage, apiFetch } from "../api.js";
import { dedupePortsByPort, normalizePort, removePortById } from "../domain.js";

export function usePortActions({ drawer, setDrawer, setPorts, reloadPorts }) {
  const [testing, setTesting] = useState(null),
    [verifying, setVerifying] = useState(null),
    [verification, setVerification] = useState(null),
    [deleting, setDeleting] = useState(null),
    [applying, setApplying] = useState(false),
    [reloading, setReloading] = useState(false),
    [applyError, setApplyError] = useState("");

  const reload = async () => {
    setReloading(true);
    setApplyError("");
    try { await reloadPorts(); }
    catch (error) { setApplyError(error.message); }
    finally { setReloading(false); }
  };
  const save = async (rawDraft, browserBinding) => {
    const draft = normalizePort(rawDraft);
    setApplying(true);
    setApplyError("");
    try {
      const response = await apiFetch(`/ports/${draft.port}`, {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          nodeId: draft.nodeId,
          nodeIds: draft.nodeIds,
          strategy: draft.strategy,
          strategyOptions: draft.strategyOptions,
          protocol: draft.protocol,
          enabled: draft.enabled,
        }),
      });
      const result = await response.json();
      if (!response.ok)
        throw new Error(apiErrorMessage(result, "端口配置应用失败"));
      if (draft.strategy === "session-round-robin" && browserBinding?.dirId) {
        const bindingResponse = await apiFetch(`/browser/roxy/bindings/${draft.port}`, {
          method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(browserBinding),
        });
        const bindingResult = await bindingResponse.json();
        if (!bindingResponse.ok) throw new Error(apiErrorMessage(bindingResult, "Roxy 窗口绑定失败"));
      } else if (browserBinding === null || draft.strategy !== "session-round-robin") {
        const bindingResponse = await apiFetch(`/browser/roxy/bindings/${draft.port}`, { method: "DELETE" });
        if (!bindingResponse.ok) throw new Error(apiErrorMessage(await bindingResponse.json(), "Roxy 窗口解绑失败"));
      }
      const applied = {
        ...draft,
        ...result,
        id:
          drawer.mode === "edit" ? drawer.id : `mihomo-listener-${draft.port}`,
        managedBy: result.embeddedCore ? "embedded-mihomo" : "mihomo",
        routeName: result.routeName || result.proxy,
        listenerName: `ppm-${draft.port}`,
        listenerCheck: null,
        lastChecked: result.reloaded ? "已写入并重载" : "已写入，等待核心重载",
      };
      setPorts((cur) =>
        dedupePortsByPort(
          drawer.mode === "edit"
            ? cur.map((p) => (p.id === drawer.id ? applied : p))
            : [...cur, applied],
        ),
      );
      setDrawer({ open: false, mode: "new", id: null });
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setApplying(false);
    }
  };
  const test = async (p) => {
    setTesting(p.id);
    setApplyError("");
    try {
      const r = await apiFetch(
          `/ports/${p.port}/${p.isGlobal ? "egress" : "test"}`,
        ),
        data = await r.json();
      if (!r.ok) throw new Error(apiErrorMessage(data, "端口检测失败"));
      const checkedAt = data.checkedAt || new Date().toISOString();
      if (p.isGlobal) {
        setPorts((cur) =>
          cur.map((x) =>
            x.id === p.id
              ? {
                  ...x,
                  egress: data,
                  listenerCheck: {
                    state: "online",
                    latencyMs: data.latencyMs,
                    checkedAt,
                  },
                  lastChecked: `出口检测 · ${data.flag || "🌐"} ${data.country} · ${data.latencyMs}ms`,
                }
              : x,
          ),
        );
      } else {
        let status = null;
        if (p.managedBy === "embedded-mihomo") {
          try {
            const statusResponse = await apiFetch(`/ports/${p.port}/status`);
            if (statusResponse.ok) status = await statusResponse.json();
          } catch {}
        }
        const active = status?.activeNodeName || null;
        setPorts((cur) =>
          cur.map((x) =>
            x.id === p.id
              ? {
                  ...x,
                  activeNodeId: status?.activeNodeId || x.activeNodeId,
                  activeNodeName: active || x.activeNodeName,
                  listenerCheck: {
                    state: data.open ? "online" : "offline",
                    latencyMs: data.open ? data.latencyMs : null,
                    checkedAt,
                  },
                  lastChecked: data.open
                    ? `监听可连接 · ${data.latencyMs}ms`
                    : "监听连接失败",
                }
              : x,
          ),
        );
      }
    } catch (error) {
      const checkedAt = new Date().toISOString();
      setApplyError(error.message);
      setPorts((cur) =>
        cur.map((x) =>
          x.id === p.id
            ? {
                ...x,
                listenerCheck: { state: "error", latencyMs: null, checkedAt },
                lastChecked: p.isGlobal ? "出口检测失败" : "监听检测异常",
              }
            : x,
        ),
      );
    } finally {
      setTesting(null);
    }
  };
  const verify = async (p) => {
    setVerifying(p.id);
    setApplyError("");
    try {
      const response = await apiFetch(`/ports/${p.port}/verify`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ attempts: 8 }),
        }),
        result = await response.json();
      if (!response.ok)
        throw new Error(apiErrorMessage(result, "代理池验证失败"));
      setVerification({ port: p.port, result });
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setVerifying(null);
    }
  };
  const remove = async (p) => {
    if (!window.confirm(`确定删除端口 ${p.port} 的代理配置吗？`)) return;
    setDeleting(p.id);
    setApplyError("");
    try {
      if (["mihomo", "embedded-mihomo"].includes(p.managedBy)) {
        const response = await apiFetch(`/ports/${p.port}`, {
            method: "DELETE",
          }),
          result = await response.json();
        if (!response.ok)
          throw new Error(apiErrorMessage(result, "端口配置删除失败"));
        if (!result.removed)
          throw new Error("该端口不是可删除的监听配置");
      }
      setPorts((cur) => removePortById(cur, p.id));
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setDeleting(null);
    }
  };

  return {
    testing, verifying, deleting, applying, reloading, applyError,
    verification, setVerification, reload, save, test, verify, remove,
  };
}
