import { useState } from "react";
import { apiErrorMessage, apiFetch } from "../api.js";
import { connectionSummary, dedupePortsByPort, normalizePort, removePortById } from "../domain.js";

async function readResult(path, options) {
  const response = await apiFetch(path, options);
  const data = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(data, "连接测试失败"));
  return data;
}

function aliasesForBrowser() {
  try {
    return JSON.parse(localStorage.getItem("ppm:aliases")) || {};
  } catch {
    return {};
  }
}

export function usePortActions({ drawer, setPorts, onSaved }) {
  const [aliases, setAliases] = useState(aliasesForBrowser);
  const [testing, setTesting] = useState(null);
  const [verification, setVerification] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [applying, setApplying] = useState(false);
  const [applyError, setApplyError] = useState("");
  const saveAlias = (port, name) => {
    const next = { ...aliases };
    if (name?.trim()) next[port] = name.trim();
    else delete next[port];
    setAliases(next);
    try {
      localStorage.setItem("ppm:aliases", JSON.stringify(next));
    } catch {
      setApplyError("当前浏览器无法保存别名");
    }
  };
  const save = async (rawDraft, browserBinding, checkAfterSave) => {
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
      if (!response.ok) throw new Error(apiErrorMessage(result, "端口配置应用失败"));
      if (draft.strategy === "session-round-robin" && browserBinding?.dirId) {
        const bindingResponse = await apiFetch(`/browser/roxy/bindings/${draft.port}`, {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(browserBinding),
        });
        const bindingResult = await bindingResponse.json();
        if (!bindingResponse.ok) throw new Error(apiErrorMessage(bindingResult, "Roxy 窗口绑定失败"));
      } else if (browserBinding === null || draft.strategy !== "session-round-robin") {
        const bindingResponse = await apiFetch(`/browser/roxy/bindings/${draft.port}`, { method: "DELETE" });
        if (!bindingResponse.ok)
          throw new Error(apiErrorMessage(await bindingResponse.json(), "Roxy 窗口解绑失败"));
      }
      const applied = {
        ...draft,
        ...result,
        activeNodeName: null,
        activeNodeId: null,
        id:
          drawer.mode === "edit"
            ? drawer.id
            : `${result.embeddedCore ? "embedded" : "mihomo"}-listener-${draft.port}`,
        managedBy: result.embeddedCore ? "embedded-mihomo" : "mihomo",
        routeName: result.routeName || result.proxy,
        listenerName: `ppm-${draft.port}`,
        listenerCheck: null,
        lastChecked: result.reloaded ? "已写入并重载" : "已写入，等待核心重载",
      };
      setPorts((cur) =>
        dedupePortsByPort(
          drawer.mode === "edit" ? cur.map((p) => (p.id === drawer.id ? applied : p)) : [...cur, applied],
        ),
      );
      saveAlias(draft.port, draft.alias);
      onSaved(draft.port);
      if (checkAfterSave && !testing && result.reloaded !== false) {
        void test(applied);
      }
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setApplying(false);
    }
  };
  const test = async (port, detailed = false) => {
    const url = "/ports/" + port.port;
    const progress = (label) => setTesting({ port: port.port, label });
    const update = (listenerCheck, patch = {}) => {
      setPorts((current) =>
        current.map((item) =>
          item.port === port.port && item.proxySession?.sessionId === port.proxySession?.sessionId
            ? {
                ...item,
                ...patch,
                listenerCheck: {
                  ...listenerCheck,
                  checkedAt: listenerCheck.checkedAt || new Date().toISOString(),
                },
              }
            : item,
        ),
      );
    };
    setApplyError("");
    progress("检查端口…");
    try {
      const listener = await readResult(url + "/test");
      if (!listener.open) {
        update({
          state: "offline",
          detail: "本地端口没有响应。请检查代理是否启用，或在设置中运行系统诊断。",
        });
        return;
      }
      progress("验证出口…");
      if (port.isGlobal) {
        const egress = await readResult(url + "/egress");
        update({ state: "online", country: egress.country, latencyMs: egress.latencyMs }, { egress });
        return;
      }
      const result = await readResult(url + "/verify", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ attempts: detailed ? 8 : 2 }),
      });
      const status =
        port.managedBy === "embedded-mihomo" ? await readResult(url + "/status").catch(() => null) : null;
      update(
        connectionSummary(result),
        status ? { activeNodeId: status.activeNodeId, activeNodeName: status.activeNodeName } : {},
      );
      if (detailed) setVerification({ port: port.port, result });
    } catch (error) {
      update({ state: "error", detail: error.message });
    } finally {
      setTesting(null);
    }
  };
  const remove = async (p) => {
    if (!window.confirm(`确定删除端口 ${p.port} 的代理配置吗？`)) return;
    setDeleting(p.id);
    setApplyError("");
    try {
      if (["mihomo", "embedded-mihomo"].includes(p.managedBy)) {
        const result = await readResult(`/ports/${p.port}`, { method: "DELETE" });
        if (!result.removed) throw new Error("该端口不是可删除的监听配置");
      }
      saveAlias(p.port, "");
      setPorts((cur) => removePortById(cur, p.id));
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setDeleting(null);
    }
  };
  const locked = !!testing || applying || !!deleting;
  return {
    aliases,
    testing,
    verification,
    setVerification,
    applying,
    applyError,
    setApplyError,
    save,
    test,
    remove,
    locked,
  };
}
