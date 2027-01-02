import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: editable IL save transaction (no recursive prompts, backup created once,
// reload failure rolls back and keeps the dirty IL document) through MainWindowViewModel/
// AssemblyEditor/AssemblyWorkspace, driven by tests/DnSpy.App.TearHost sr* ops.
type Act =
  | { op: "openIl" }
  | { op: "editIl" }
  | { op: "failReload" }
  | { op: "saveIl" };

type Snap = {
  ok: boolean;
  dirty: boolean;
  hasInMemory: boolean;
  pathName: string;
  prompts: number;
  docCount: number;
  aDocCount: number;
  bDocCount: number;
  tabGroups: number;
  ilOpen: boolean;
  ilDirty: boolean;
  backupExists: boolean;
  last: { action?: string; ok?: boolean; path?: string; reused?: boolean };
};

interface State {
  ilOpen: boolean;
  ilDirty: boolean;
  armedFail: boolean;
  aDocCount: number;
  bDocCount: number;
  tabGroups: number;
}

const app = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "srParityReset", mode: "il" });
    if (!reply.ok) throw new Error("srParityReset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(hostApp, action) {
    const req: Record<string, unknown> = { op: "srSnapshot" };
    if (action.op === "openIl") req.op = "srOpenIlA";
    else if (action.op === "editIl") req.op = "srEditIlA";
    else if (action.op === "failReload") req.op = "srFailIlReloadOnce";
    else if (action.op === "saveIl") req.op = "srSaveIlA";
    const reply = await hostApp.harness.request(req);
    if (!reply.ok) throw new Error("il parity action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (hostApp) => (await hostApp.harness.request({ op: "srSnapshot" })) as Snap,
});

export default test<Act, State, { app: typeof app }>({
  id: "save-il-parity",
  maxSteps: 12,
  hosts: { app },
  state: () => ({
    ilOpen: false,
    ilDirty: false,
    armedFail: false,
    aDocCount: 1,
    bDocCount: 1,
    tabGroups: 1,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "openIl" }, 3),
      choice<Act>({ op: "editIl" }, 3),
      choice<Act>({ op: "failReload" }, 2),
      choice<Act>({ op: "saveIl" }, 4),
    ];
  },
  act(w, action) {
    w.hosts.app.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const st = w.state;
    const last = snap.last ?? {};
    assert(snap.docCount === snap.aDocCount + snap.bDocCount, "doc-count-sum", JSON.stringify(snap));
    assert(snap.prompts === 0, "il-flow-no-prompts", "prompts=" + snap.prompts);
    assert(snap.pathName === "TearA.dll", "il-path-stable", snap.pathName);
    if (action.op === "openIl") {
      if (!st.ilOpen) {
        st.ilOpen = true;
        st.aDocCount = 2;
        assert(snap.ilDirty === false, "open-il-clean", JSON.stringify(snap));
      }
      assert(last.ok === true, "open-il-ok", JSON.stringify(last));
      assert(snap.ilOpen === true, "open-il-open", JSON.stringify(snap));
      assert(snap.aDocCount === 2 && snap.bDocCount === 1, "open-il-docs", JSON.stringify(snap));
      assert(snap.tabGroups === st.tabGroups, "open-il-groups", "groups=" + snap.tabGroups);
      return;
    }
    if (action.op === "editIl") {
      if (!st.ilOpen) {
        assert(last.ok === false, "edit-il-without-doc-rejected", JSON.stringify(last));
        assert(snap.ilOpen === false && snap.ilDirty === false, "edit-il-without-doc-no-change", JSON.stringify(snap));
        return;
      }
      st.ilDirty = true;
      assert(last.ok === true, "edit-il-ok", JSON.stringify(last));
      assert(snap.ilDirty === true && snap.ilOpen === true, "edit-il-dirty", JSON.stringify(snap));
      assert(snap.dirty === false && snap.hasInMemory === false, "edit-il-keeps-assembly-flags", JSON.stringify(snap));
      assert(snap.aDocCount === 2 && snap.bDocCount === 1, "edit-il-docs", JSON.stringify(snap));
      return;
    }
    if (action.op === "failReload") {
      st.armedFail = true;
      assert(last.ok === true, "arm-fail-ok", JSON.stringify(last));
      assert(snap.ilOpen === st.ilOpen && snap.ilDirty === st.ilDirty, "arm-fail-no-change", JSON.stringify(snap));
      return;
    }
    if (action.op === "saveIl") {
      const canSave = st.ilOpen && st.ilDirty;
      const expectFail = canSave && st.armedFail;
      st.armedFail = false;
      if (!canSave) {
        assert(last.ok === false, "save-il-without-dirty-rejected", JSON.stringify(last));
        assert(snap.ilOpen === st.ilOpen && snap.ilDirty === st.ilDirty, "save-il-no-change", JSON.stringify(snap));
        return;
      }
      if (expectFail) {
        st.ilDirty = true;
        assert(last.ok === false, "save-il-reload-failure", JSON.stringify(last));
        assert(snap.ilOpen === true && snap.ilDirty === true, "save-il-failure-keeps-dirty-doc", JSON.stringify(snap));
        assert(snap.backupExists === true, "save-il-failure-restores-backup", JSON.stringify(snap));
      } else {
        st.ilDirty = false;
        st.ilOpen = true;
        assert(last.ok === true, "save-il-success", JSON.stringify(last));
        assert(snap.ilOpen === true && snap.ilDirty === false, "save-il-success-clean-doc", JSON.stringify(snap));
        assert(snap.backupExists === true, "save-il-success-backup", JSON.stringify(snap));
      }
      assert(snap.dirty === false && snap.hasInMemory === false, "save-il-assembly-clean", JSON.stringify(snap));
      assert(snap.aDocCount === 2 && snap.bDocCount === 1, "save-il-docs-preserved", JSON.stringify(snap));
      assert(snap.tabGroups === st.tabGroups, "save-il-groups-preserved", "groups=" + snap.tabGroups);
      return;
    }
  },
  check(w) {
    const snap = w.snapshots.app;
    assert(snap.bDocCount === 1, "b-doc-preserved", "bDocCount=" + snap.bDocCount);
    assert(snap.aDocCount === (snap.ilOpen ? 2 : 1), "a-doc-count", "aDocCount=" + snap.aDocCount);
    assert(snap.tabGroups === 1, "group-layout-preserved", "groups=" + snap.tabGroups);
    assert(snap.dirty === false && snap.hasInMemory === false, "assembly-clean", JSON.stringify(snap));
    if (!snap.ilOpen) assert(snap.ilDirty === false, "no-il-dirty-without-doc", JSON.stringify(snap));
    w.collect((snap.ilOpen ? (snap.ilDirty ? "il-dirty" : "il-clean") : "no-il") + (snap.backupExists ? "-bak" : ""));
  },
});
