import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: save-as/save-options path adoption, dirty/in-memory state, scoped reload,
// and reload failure rollback through MainWindowViewModel/AssemblyWorkspace/AssemblyEditor,
// driven by tests/DnSpy.App.TearHost sr* ops.
const SAVE_PROMPT = "The file hasn't been saved yet. Do you want to save it before continuing?";

type PromptAction = "Cancel" | "DontSave" | "Save";
type Act =
  | { op: "makeDirty" }
  | { op: "prompt"; action: PromptAction }
  | { op: "saveAs" }
  | { op: "saveOptions" }
  | { op: "corrupt" }
  | { op: "reload" };

type Snap = {
  ok: boolean;
  dirty: boolean;
  hasInMemory: boolean;
  pathName: string;
  prompts: number;
  lastPrompt: string;
  docCount: number;
  aDocCount: number;
  bDocCount: number;
  tabGroups: number;
  last: { action?: string; ok?: boolean; path?: string };
};

interface State {
  dirty: boolean;
  inMemory: boolean;
  corrupt: boolean;
  pathName: string;
  prompts: number;
  pendingPrompts: PromptAction[];
  aDocCount: number;
  bDocCount: number;
  tabGroups: number;
}

const app = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "srParityReset", mode: "reload" });
    if (!reply.ok) throw new Error("srParityReset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(hostApp, action) {
    const req: Record<string, unknown> = { op: "srParitySnapshot" };
    if (action.op === "makeDirty") req.op = "srMakeDirty";
    else if (action.op === "prompt") { req.op = "srPrompt"; req.action = action.action; }
    else if (action.op === "saveAs") req.op = "srSaveAs";
    else if (action.op === "saveOptions") req.op = "srSaveOptions";
    else if (action.op === "corrupt") req.op = "srCorrupt";
    else if (action.op === "reload") req.op = "srReloadA";
    const reply = await hostApp.harness.request(req);
    if (!reply.ok) throw new Error("sr parity action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (hostApp) => (await hostApp.harness.request({ op: "srSnapshot" })) as Snap,
});

export default test<Act, State, { app: typeof app }>({
  id: "save-reload-parity",
  maxSteps: 14,
  hosts: { app },
  state: () => ({
    dirty: false,
    inMemory: false,
    corrupt: false,
    pathName: "TearA.dll",
    prompts: 0,
    pendingPrompts: [],
    aDocCount: 1,
    bDocCount: 1,
    tabGroups: 1,
  }),
  choices(w): Choice<Act>[] {
    const choices: Choice<Act>[] = [];
    if (!w.state.corrupt)
      choices.push(choice<Act>({ op: "makeDirty" }, 3));
    choices.push(
      choice<Act>({ op: "prompt", action: "Cancel" }, 2),
      choice<Act>({ op: "prompt", action: "DontSave" }, 2),
      choice<Act>({ op: "prompt", action: "Save" }, 2),
      choice<Act>({ op: "saveAs" }, 3),
      choice<Act>({ op: "saveOptions" }, 2),
      choice<Act>({ op: "corrupt" }, 2),
      choice<Act>({ op: "reload" }, 4)
    );
    return choices;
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
    if (action.op === "prompt") {
      st.pendingPrompts.push(action.action);
      assert(snap.prompts === st.prompts, "prompt-queue-does-not-prompt", "prompts=" + snap.prompts);
      return;
    }
    if (action.op === "makeDirty") {
      st.dirty = true;
      st.inMemory = true;
      assert(snap.dirty === true && snap.hasInMemory === true, "make-dirty-flags", JSON.stringify(snap));
      assert(snap.aDocCount === st.aDocCount && snap.bDocCount === st.bDocCount, "make-dirty-docs", JSON.stringify(snap));
      assert(snap.tabGroups === st.tabGroups, "make-dirty-groups", "groups=" + snap.tabGroups);
      return;
    }
    if (action.op === "saveAs" || action.op === "saveOptions") {
      st.dirty = false;
      st.inMemory = false;
      st.corrupt = false;
      st.pathName = action.op === "saveAs" ? "TearA-Copy.dll" : "TearA-Options.dll";
      assert(last.ok === true, action.op + "-ok", JSON.stringify(last));
      assert(snap.pathName === st.pathName, action.op + "-path", snap.pathName);
      assert(snap.dirty === false && snap.hasInMemory === false, action.op + "-clean-flags", JSON.stringify(snap));
      assert(snap.aDocCount === st.aDocCount && snap.bDocCount === st.bDocCount, action.op + "-keeps-docs", JSON.stringify(snap));
      assert(snap.tabGroups === st.tabGroups, action.op + "-keeps-groups", "groups=" + snap.tabGroups);
      assert(snap.prompts === st.prompts, action.op + "-no-prompt", "prompts=" + snap.prompts);
      return;
    }
    if (action.op === "corrupt") {
      st.corrupt = true;
      assert(last.ok === true, "corrupt-ok", JSON.stringify(last));
      assert(snap.pathName === st.pathName, "corrupt-keeps-path", snap.pathName);
      assert(snap.dirty === st.dirty && snap.hasInMemory === st.inMemory, "corrupt-keeps-flags", JSON.stringify(snap));
      assert(snap.aDocCount === st.aDocCount && snap.bDocCount === st.bDocCount, "corrupt-keeps-docs", JSON.stringify(snap));
      return;
    }
    if (action.op === "reload") {
      const wasDirty = st.dirty;
      const wasCorrupt = st.corrupt;
      let prompt: PromptAction | null = null;
      if (wasDirty) {
        assert(snap.prompts === st.prompts + 1, "reload-prompt-count", "prompts=" + snap.prompts);
        assert(snap.lastPrompt === SAVE_PROMPT, "reload-prompt-message", snap.lastPrompt);
        st.prompts++;
        prompt = st.pendingPrompts.shift() ?? "DontSave";
      } else {
        assert(snap.prompts === st.prompts, "reload-no-prompt", "prompts=" + snap.prompts);
      }
      const expectedOk = wasDirty && prompt === "Cancel"
        ? false
        : !wasCorrupt || (wasDirty && prompt === "Save");
      assert(last.ok === expectedOk, "reload-result", "ok=" + last.ok + " expected=" + expectedOk + " dirty=" + wasDirty + " corrupt=" + wasCorrupt + " prompt=" + prompt);
      if (expectedOk) {
        st.dirty = false;
        st.inMemory = false;
        st.corrupt = false;
      }
      assert(snap.pathName === st.pathName, "reload-keeps-path", snap.pathName);
      assert(snap.dirty === st.dirty, "reload-dirty-state", "dirty=" + snap.dirty + " expected=" + st.dirty);
      assert(snap.hasInMemory === st.inMemory, "reload-inmemory-state", "inMemory=" + snap.hasInMemory + " expected=" + st.inMemory);
      assert(snap.aDocCount === st.aDocCount && snap.bDocCount === st.bDocCount, "reload-keeps-docs", JSON.stringify(snap));
      assert(snap.tabGroups === st.tabGroups, "reload-keeps-groups", "groups=" + snap.tabGroups);
      return;
    }
  },
  check(w) {
    const snap = w.snapshots.app;
    assert(snap.aDocCount === 1, "a-doc-preserved", "aDocCount=" + snap.aDocCount);
    assert(snap.bDocCount === 1, "b-doc-preserved", "bDocCount=" + snap.bDocCount);
    assert(snap.tabGroups === 1, "group-layout-preserved", "groups=" + snap.tabGroups);
    assert(snap.dirty === snap.hasInMemory, "dirty-inmemory-aligned", "dirty=" + snap.dirty + " inMemory=" + snap.hasInMemory);
    w.collect(snap.pathName + (snap.dirty ? "-dirty" : "-clean"));
  },
});
