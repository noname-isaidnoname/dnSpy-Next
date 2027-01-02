import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: hex open/edit/save-back/save-to-new-path path+dirty+document refresh
// through MainWindowViewModel/AssemblyEditor/HexDocument, driven by tests/DnSpy.App.TearHost sr* ops.
type Act =
  | { op: "openHex" }
  | { op: "editHex" }
  | { op: "saveHexSame" }
  | { op: "saveHexOther" }
  | { op: "saveAs" };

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
  hexOpen: boolean;
  hexDirty: boolean;
  hexPathName: string;
  last: { action?: string; ok?: boolean; path?: string; reused?: boolean };
};

interface State {
  hexOpen: boolean;
  hexDirty: boolean;
  pathName: string;
  aDocCount: number;
  bDocCount: number;
  tabGroups: number;
}

const app = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "srParityReset", mode: "hex" });
    if (!reply.ok) throw new Error("srParityReset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(hostApp, action) {
    const req: Record<string, unknown> = { op: "srSnapshot" };
    if (action.op === "openHex") req.op = "srOpenHexA";
    else if (action.op === "editHex") req.op = "srEditHexA";
    else if (action.op === "saveHexSame") req.op = "srSaveHexSame";
    else if (action.op === "saveHexOther") req.op = "srSaveHexOther";
    else if (action.op === "saveAs") req.op = "srSaveAs";
    const reply = await hostApp.harness.request(req);
    if (!reply.ok) throw new Error("hex parity action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (hostApp) => (await hostApp.harness.request({ op: "srSnapshot" })) as Snap,
});

export default test<Act, State, { app: typeof app }>({
  id: "save-hex-parity",
  maxSteps: 12,
  hosts: { app },
  state: () => ({
    hexOpen: false,
    hexDirty: false,
    pathName: "TearA.dll",
    aDocCount: 1,
    bDocCount: 1,
    tabGroups: 1,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "openHex" }, 3),
      choice<Act>({ op: "editHex" }, 3),
      choice<Act>({ op: "saveHexSame" }, 3),
      choice<Act>({ op: "saveHexOther" }, 3),
      choice<Act>({ op: "saveAs" }, 2),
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
    assert(snap.prompts === 0, "hex-flow-no-prompts", "prompts=" + snap.prompts);
    if (action.op === "openHex") {
      st.hexOpen = true;
      st.aDocCount = 2;
      assert(last.ok === true, "open-hex-ok", JSON.stringify(last));
      assert(snap.hexOpen === true, "open-hex-open", JSON.stringify(snap));
      assert(snap.aDocCount === 2, "open-hex-adds-tab", "aDocCount=" + snap.aDocCount);
      assert(snap.hexPathName === st.pathName, "open-hex-path", snap.hexPathName);
      assert(snap.hexDirty === st.hexDirty, "open-hex-keeps-dirty", "hexDirty=" + snap.hexDirty);
      assert(snap.tabGroups === st.tabGroups, "open-hex-keeps-groups", "groups=" + snap.tabGroups);
      return;
    }
    if (action.op === "editHex") {
      if (!st.hexOpen) {
        assert(last.ok === false, "edit-without-hex-rejected", JSON.stringify(last));
        assert(snap.hexOpen === false && snap.hexDirty === false, "edit-without-hex-no-change", JSON.stringify(snap));
        return;
      }
      st.hexDirty = !st.hexDirty;
      assert(last.ok === true, "edit-hex-ok", JSON.stringify(last));
      assert(snap.hexDirty === st.hexDirty, "edit-hex-dirty", "hexDirty=" + snap.hexDirty + " expected=" + st.hexDirty);
      assert(snap.dirty === false && snap.hasInMemory === false, "edit-hex-keeps-assembly-clean", JSON.stringify(snap));
      assert(snap.hexPathName === st.pathName, "edit-hex-path", snap.hexPathName);
      return;
    }
    if (action.op === "saveHexSame") {
      if (!st.hexOpen) {
        assert(last.ok === false, "save-same-without-hex-rejected", JSON.stringify(last));
        assert(snap.hexOpen === false && snap.hexDirty === false, "save-same-without-hex-no-change", JSON.stringify(snap));
        return;
      }
      st.hexDirty = false;
      st.aDocCount = 2;
      assert(last.ok === true, "save-same-ok", JSON.stringify(last));
      assert(snap.hexOpen === true && snap.hexDirty === false, "save-same-cleans-hex", JSON.stringify(snap));
      assert(snap.dirty === false && snap.hasInMemory === false, "save-same-cleans-assembly", JSON.stringify(snap));
      assert(snap.pathName === st.pathName, "save-same-keeps-path", snap.pathName);
      assert(snap.hexPathName === st.pathName, "save-same-hex-path", snap.hexPathName);
      assert(snap.aDocCount === 2 && snap.bDocCount === 1, "save-same-refreshes-a-docs", JSON.stringify(snap));
      return;
    }
    if (action.op === "saveHexOther") {
      if (!st.hexOpen) {
        assert(last.ok === false, "save-other-without-hex-rejected", JSON.stringify(last));
        assert(snap.pathName === st.pathName && snap.hexDirty === false, "save-other-without-hex-no-change", JSON.stringify(snap));
        return;
      }
      st.hexDirty = false;
      st.pathName = "TearA-HexSaved.dll";
      st.aDocCount = 2;
      assert(last.ok === true, "save-other-ok", JSON.stringify(last));
      assert(snap.pathName === st.pathName, "save-other-adopts-path", snap.pathName);
      assert(snap.hexPathName === st.pathName, "save-other-hex-path", snap.hexPathName);
      assert(snap.hexDirty === false && snap.hexOpen === true, "save-other-cleans-hex", JSON.stringify(snap));
      assert(snap.dirty === false && snap.hasInMemory === false, "save-other-cleans-assembly", JSON.stringify(snap));
      assert(snap.aDocCount === 2 && snap.bDocCount === 1, "save-other-docs", JSON.stringify(snap));
      return;
    }
    if (action.op === "saveAs") {
      st.pathName = "TearA-Copy.dll";
      assert(last.ok === true, "save-as-ok", JSON.stringify(last));
      assert(snap.pathName === st.pathName, "save-as-adopts-path", snap.pathName);
      assert(snap.dirty === false && snap.hasInMemory === false, "save-as-clean", JSON.stringify(snap));
      assert(snap.hexOpen === st.hexOpen, "save-as-keeps-hex-open", JSON.stringify(snap));
      assert(snap.hexDirty === st.hexDirty, "save-as-keeps-hex-dirty", "hexDirty=" + snap.hexDirty);
      assert(snap.aDocCount === (st.hexOpen ? 2 : 1), "save-as-doc-count", "aDocCount=" + snap.aDocCount);
      if (st.hexOpen) assert(snap.hexPathName === st.pathName, "save-as-rebinds-hex-path", snap.hexPathName);
      else assert(snap.hexPathName === "", "save-as-no-hex-path", snap.hexPathName);
      return;
    }
  },
  check(w) {
    const snap = w.snapshots.app;
    assert(snap.dirty === false && snap.hasInMemory === false, "assembly-clean", JSON.stringify(snap));
    assert(snap.bDocCount === 1, "b-doc-preserved", "bDocCount=" + snap.bDocCount);
    assert(snap.aDocCount === (snap.hexOpen ? 2 : 1), "a-doc-count", "aDocCount=" + snap.aDocCount + " hexOpen=" + snap.hexOpen);
    assert(snap.tabGroups === 1, "group-layout-preserved", "groups=" + snap.tabGroups);
    if (snap.hexOpen) assert(snap.hexPathName === snap.pathName, "hex-path-follows-assembly", "hex=" + snap.hexPathName + " asm=" + snap.pathName);
    else assert(snap.hexPathName === "", "no-hex-path", snap.hexPathName);
    w.collect(snap.pathName + (snap.hexOpen ? (snap.hexDirty ? "-hex-dirty" : "-hex-clean") : "-no-hex"));
  },
});
