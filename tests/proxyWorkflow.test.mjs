import test from "node:test";
import assert from "node:assert/strict";
import {
  changeSelection,
  connectionSummary,
  enrichPort,
  filterPorts,
  poolLabel,
  proxyName,
  restoreListeners,
  validatePortDraft,
} from "../src/domain.js";

const single = {
  id: "a",
  port: 17900,
  nodeIds: ["jp"],
  enabled: true,
  strategy: "select",
  protocol: "Mixed",
};
const nodes = [
  { id: "jp", country: "日本" },
  { id: "us", country: "美国" },
];
test("new proxies follow the selected count until a strategy is explicitly chosen", () => {
  const pair = changeSelection(single, ["jp", "us"], true);
  assert.equal(pair.strategy, "fallback");
  assert.equal(changeSelection(pair, ["jp"], true).strategy, "select");
  const fixed = changeSelection(pair, ["jp"], false);
  assert.equal(fixed.strategy, "fallback");
  assert.match(validatePortDraft(fixed, []), /2/);
  assert.equal(validatePortDraft(changeSelection(pair, ["jp"], true), []), "");
  assert.match(
    validatePortDraft(
      changeSelection(
        pair,
        Array.from({ length: 65 }, (_, i) => String(i)),
        true,
      ),
      [],
    ),
    /64/,
  );
});
test("proxy names can be searched by region, port or local alias", () => {
  const filters = { status: "已启用", provider: "全部订阅", country: "全部国家", query: "日本代理" };
  assert.equal(filterPorts([single], filters, nodes).length, 1);
  assert.equal(
    filterPorts([{ ...single, alias: "测试工具" }], { ...filters, query: "测试" }, nodes).length,
    1,
  );
  assert.equal(filterPorts([{ ...single, enabled: false }], { ...filters, query: "17900" }, nodes).length, 0);
  assert.equal(proxyName({ nodes }), "多地区代理");
});
test("proxy and pool names remain distinguishable after the subscription retires an ID", () => {
  const retired = enrichPort({ ...single, configuredNodeName: "日本 Y04" }, []);
  assert.equal(proxyName(retired), "日本 Y04");
  assert.equal(poolLabel(retired), "日本 Y04 · 17900 · 关联节点已失效 · 固定节点");
  const renamed = { ...retired, alias: "模拟器测试" };
  assert.equal(proxyName(renamed), "模拟器测试");
  assert.equal(poolLabel(renamed), "模拟器测试 · 17900 · 关联节点已失效 · 日本 Y04 · 固定节点");
  assert.match(poolLabel(renamed, { address: true }), /模拟器测试 · 127.0.0.1:17900 .*Mixed/);
  assert.equal(proxyName({ port: 17901 }), "本地代理 17901");
  const live = enrichPort(single, [{ ...nodes[0], name: "日本 Y02" }]);
  assert.equal(poolLabel(live), "日本代理 · 17900 · 日本 Y02 · 固定节点");
});
test("connection status distinguishes partial and failed egress from a working proxy", () => {
  const result = {
    attempts: 2,
    successes: 2,
    failures: 0,
    distribution: [{ country: "日本", averageLatencyMs: 23 }],
  };
  assert.equal(connectionSummary(result).state, "online");
  assert.equal(connectionSummary({ ...result, successes: 1, failures: 1 }).state, "partial");
  assert.equal(
    connectionSummary({ ...result, successes: 0, failures: 2, distribution: [] }).state,
    "offline",
  );
});
test("refresh keeps matching checks but clears them on route or session changes", () => {
  const previous = restoreListeners([single], []);
  previous[0].listenerCheck = { state: "online" };
  assert.equal(restoreListeners([single], previous)[0].listenerCheck.state, "online");
  for (const patch of [{ nodeIds: ["us"] }, { enabled: false }, { proxySession: { sessionId: "new" } }]) {
    assert.equal(restoreListeners([{ ...single, ...patch }], previous)[0].listenerCheck, undefined);
  }
});
