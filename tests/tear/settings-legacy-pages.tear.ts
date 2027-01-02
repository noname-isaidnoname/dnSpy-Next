import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: classic extension settings page placement/ordering, OnApply(IAppRefreshSettings),
// OnClosed on OK/cancel, and IAppSettingsModifiedListener refresh dispatch through
// LegacySettingsPageAdapter/SettingsDialog (tests/DnSpy.App.TearHost legacySettingsPages* ops).
type Act =
  | { op: "open" }
  | { op: "save" }
  | { op: "cancel" }
  | { op: "shutdown" };

type Snap = {
  ok: boolean;
  rootTitles?: string[];
  compilerTitles?: string[];
  events?: string[];
  applyCount?: number;
  apply2ClosedCount?: number;
  topClosedCount?: number;
  listenerCount?: number;
  listenerValue?: string;
};

interface State {
  opened: boolean;
  savedOnce: boolean;
  savedApplyCount: number;
  savedClosedCount: number;
  cancelled: boolean;
}

const legacy = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    return { harness: getHarness() };
  },
  async act(app, action) {
    const map: Record<Act["op"], string> = {
      open: "legacySettingsPagesOpen",
      save: "legacySettingsPagesSave",
      cancel: "legacySettingsPagesCancel",
      shutdown: "legacySettingsPagesShutdown",
    };
    const reply = await app.harness.request({ op: map[action.op] });
    if (!reply.ok) throw new Error("legacy settings pages op failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "legacySettingsPagesSnapshot" })) as Snap,
});

export default test<Act, State, { legacy: typeof legacy }>({
  id: "legacy-settings-pages-lifecycle-placement",
  maxSteps: 3,
  hosts: { legacy },
  state: () => ({ opened: false, savedOnce: false, savedApplyCount: 0, savedClosedCount: 0, cancelled: false }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "open" }, 2),
      choice<Act>({ op: "save" }, 2),
      choice<Act>({ op: "cancel" }, 2),
      choice<Act>({ op: "shutdown" }, 1),
    ];
  },
  act(w, action) {
    if (action.op === "open") w.state.opened = true;
    w.hosts.legacy.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "open") {
      assert((snap.rootTitles ?? []).includes("Tear Top Settings"), "open-root-top-page", JSON.stringify(snap.rootTitles));
      assert(!(snap.rootTitles ?? []).includes("Tear Compiler Extra"), "open-compiler-not-root", JSON.stringify(snap.rootTitles));
      assert((snap.compilerTitles ?? []).includes("Tear Compiler Extra"), "open-compiler-child", JSON.stringify(snap.compilerTitles));
      assert((snap.compilerTitles ?? [])[(snap.compilerTitles ?? []).length - 1] === "Tear Compiler Extra", "open-compiler-order-last", JSON.stringify(snap.compilerTitles));
      assert((snap.applyCount ?? 0) === 0, "open-no-apply", String(snap.applyCount));
      w.state.opened = true;
    } else if (action.op === "save") {
      assert((snap.applyCount ?? 0) === 1, "save-apply-once", String(snap.applyCount));
      assert((snap.apply2ClosedCount ?? 0) === 1, "save-apply2-closed-once", String(snap.apply2ClosedCount));
      assert((snap.topClosedCount ?? 0) === 1, "save-top-closed-once", String(snap.topClosedCount));
      assert((snap.listenerCount ?? 0) === 1, "save-listener-once", String(snap.listenerCount));
      assert(snap.listenerValue === "TearListener:True:refresh-value", "save-listener-refresh", String(snap.listenerValue));
      assert((snap.events ?? []).includes("TearTop:Applied"), "save-top-applied", JSON.stringify(snap.events));
      w.state.savedOnce = true;
      w.state.savedApplyCount = snap.applyCount ?? 0;
      w.state.savedClosedCount = snap.topClosedCount ?? 0;
      w.state.cancelled = false;
    } else if (action.op === "cancel") {
      assert((snap.applyCount ?? 0) === 0, "cancel-no-apply", String(snap.applyCount));
      assert((snap.apply2ClosedCount ?? 0) === 1, "cancel-apply2-closed-once", String(snap.apply2ClosedCount));
      assert((snap.topClosedCount ?? 0) === 1, "cancel-top-closed-once", String(snap.topClosedCount));
      assert((snap.listenerCount ?? 0) === 0, "cancel-no-listener", String(snap.listenerCount));
      w.state.cancelled = true;
    }
  },
  check(w) {
    const snap = w.snapshots.legacy as Snap | undefined;
    if (w.state.opened && snap?.compilerTitles !== undefined && snap.compilerTitles.length > 0) {
      assert(snap.compilerTitles.includes("Tear Compiler Extra"), "check-compiler-child", JSON.stringify(snap.compilerTitles));
      assert((snap.rootTitles ?? []).includes("Tear Top Settings"), "check-root-top", JSON.stringify(snap.rootTitles));
      assert(!(snap.rootTitles ?? []).includes("Tear Compiler Extra"), "check-compiler-not-root", JSON.stringify(snap.rootTitles));
    }
  },
});
