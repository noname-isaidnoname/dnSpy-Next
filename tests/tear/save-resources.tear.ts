import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: DocumentSaver prompts, Save All/save flows and resource scope saving through
// MainWindowViewModel/DocumentSaver/ResourceOperations, driven by tests/DnSpy.App.TearHost.
const TINY_PNG_HEX =
  "89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C4890000000D4944415478DA6364F8CF500F00038601805A347D6B0000000049454E44AE426082";

type PromptAction = "Cancel" | "DontSave" | "Save";
type Act =
  | { op: "makeDirty" }
  | { op: "prompt"; action: PromptAction }
  | { op: "closeAssembly" }
  | { op: "reloadAssembly" }
  | { op: "saveElementDeserLogo" }
  | { op: "saveElementRawLogo" }
  | { op: "saveElementRawGreeting" }
  | { op: "saveContainerDeser" }
  | { op: "saveContainerRaw" }
  | { op: "createBitmap" }
  | { op: "createImageList" }
  | { op: "editImageListEmpty" }
  | { op: "resetDialogs" };

type ElementSnap = { name: string; type: string; typeName: string };
type Snap = {
  ok: boolean;
  assemblyCount: number;
  dirty: boolean;
  types: number;
  resourceElements: ElementSnap[];
  prompts: number;
  lastPrompt: string;
  status: string;
  last: {
    action?: string;
    ok?: boolean;
    count?: number;
    hex?: string;
    files?: { name: string; size: number }[];
    canSave?: boolean;
    built?: boolean;
    error?: string;
  };
};

interface State {
  loaded: boolean;
  dirty: boolean;
  prompts: number;
  pendingPrompts: PromptAction[];
  hasImageList: boolean;
  persistedElements: number;
}

const app = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "srReset" });
    if (!reply.ok) throw new Error("srReset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(hostApp, action) {
    const req: Record<string, unknown> = { op: "srSnapshot" };
    if (action.op === "makeDirty") req.op = "srMakeDirty";
    else if (action.op === "prompt") { req.op = "srPrompt"; req.action = action.action; }
    else if (action.op === "closeAssembly") req.op = "srCloseAssembly";
    else if (action.op === "reloadAssembly") req.op = "srReloadAssembly";
    else if (action.op === "saveElementDeserLogo") { req.op = "srSaveElement"; req.element = "logo.png"; req.raw = false; }
    else if (action.op === "saveElementRawLogo") { req.op = "srSaveElement"; req.element = "logo.png"; req.raw = true; }
    else if (action.op === "saveElementRawGreeting") { req.op = "srSaveElement"; req.element = "Greeting"; req.raw = true; }
    else if (action.op === "saveContainerDeser") { req.op = "srSaveContainer"; req.raw = false; }
    else if (action.op === "saveContainerRaw") { req.op = "srSaveContainer"; req.raw = true; }
    else if (action.op === "createBitmap") req.op = "srCreateBitmap";
    else if (action.op === "createImageList") req.op = "srCreateImageList";
    else if (action.op === "editImageListEmpty") req.op = "srEditImageListEmpty";
    else if (action.op === "resetDialogs") req.op = "srResetDialogs";
    const reply = await hostApp.harness.request(req);
    if (!reply.ok) throw new Error("sr action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (hostApp) => (await hostApp.harness.request({ op: "srSnapshot" })) as Snap,
});

export default test<Act, State, { app: typeof app }>({
  id: "save-resources-parity",
  maxSteps: 12,
  hosts: { app },
  state: () => ({
    loaded: true,
    dirty: true,
    prompts: 0,
    pendingPrompts: [],
    hasImageList: false,
    persistedElements: 0,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "makeDirty" }, 3),
      choice<Act>({ op: "prompt", action: "Cancel" }, 3),
      choice<Act>({ op: "prompt", action: "DontSave" }, 2),
      choice<Act>({ op: "prompt", action: "Save" }, 3),
      choice<Act>({ op: "closeAssembly" }, 3),
      choice<Act>({ op: "reloadAssembly" }, 3),
      choice<Act>({ op: "saveElementDeserLogo" }, 2),
      choice<Act>({ op: "saveElementRawLogo" }, 1),
      choice<Act>({ op: "saveElementRawGreeting" }, 1),
      choice<Act>({ op: "saveContainerDeser" }, 2),
      choice<Act>({ op: "saveContainerRaw" }, 1),
      choice<Act>({ op: "createBitmap" }, 1),
      choice<Act>({ op: "createImageList" }, 2),
      choice<Act>({ op: "editImageListEmpty" }, 1),
      choice<Act>({ op: "resetDialogs" }, 2),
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
    if (action.op === "prompt") {
      st.pendingPrompts.push(action.action);
      return;
    }
    if (action.op === "makeDirty") {
      if (st.loaded) st.dirty = true;
      assert(snap.dirty === st.dirty, "make-dirty-state", "dirty=" + snap.dirty);
      return;
    }
    if (action.op === "closeAssembly" || action.op === "reloadAssembly") {
      const wasLoaded = st.loaded;
      if (!wasLoaded) {
        const okUnloaded = action.op === "closeAssembly";
        assert(last.ok === okUnloaded, action.op + "-unloaded-result", "ok=" + last.ok);
        return;
      }
      const prompted = st.dirty;
      if (prompted) {
        assert(snap.prompts === st.prompts + 1, "prompt-count", "prompts=" + snap.prompts);
        assert(snap.lastPrompt === "The file hasn't been saved yet. Do you want to save it before continuing?", "prompt-message", snap.lastPrompt);
        st.prompts++;
      }
      const prompt: PromptAction | null = prompted ? (st.pendingPrompts.shift() ?? "DontSave") : null;
      const ok = !prompted || prompt !== "Cancel";
      assert(last.ok === ok, action.op + "-result", "ok=" + last.ok + " expected=" + ok + " prompt=" + prompt);
      if (action.op === "closeAssembly") {
        st.loaded = ok ? false : st.loaded;
        if (ok) st.dirty = false;
        assert(snap.assemblyCount === (st.loaded ? 1 : 0), "close-assembly-count", "count=" + snap.assemblyCount);
        if (!ok) {
          assert(snap.dirty === true, "close-cancel-keeps-dirty", "dirty=" + snap.dirty);
        }
      } else {
        st.loaded = ok ? true : st.loaded;
        if (ok) st.dirty = false;
        assert(snap.assemblyCount === (st.loaded ? 1 : 0), "reload-assembly-count", "count=" + snap.assemblyCount);
        assert(snap.dirty === st.dirty, "reload-dirty-state", "dirty=" + snap.dirty + " expected=" + st.dirty);
        if (ok) st.hasImageList = snap.resourceElements.some((e) => e.name === "tear.ImageList");
      }
      return;
    }
    if (action.op.startsWith("save")) {
      const names = snap.resourceElements.map((e) => e.name);
      const hasResource = names.length > 0;
      const expectedOk = st.loaded && (action.op.includes("Logo") ? names.includes("logo.png") : action.op.includes("Greeting") ? names.includes("Greeting") : hasResource);
      assert(last.ok === expectedOk, "save-expected-ok", "ok=" + last.ok + " expected=" + expectedOk + " names=" + JSON.stringify(names));
      if (!expectedOk) return;
      if (action.op === "saveElementDeserLogo") {
        assert(last.count === 1, "element-save-one", "count=" + last.count);
        assert(last.hex === TINY_PNG_HEX, "element-deser-image-bytes", "hex=" + last.hex);
      } else if (action.op === "saveElementRawLogo") {
        assert(last.count === 1, "element-raw-one", "count=" + last.count);
        assert(last.hex !== TINY_PNG_HEX, "element-raw-is-wrapper", "raw unexpectedly equals image bytes");
        assert(last.hex?.startsWith("0001000000"), "element-raw-wrapper-header", "hex=" + last.hex?.slice(0, 20));
      } else if (action.op === "saveElementRawGreeting") {
        assert(last.count === 1, "element-string-one", "count=" + last.count);
        assert(last.hex === "0568656C6C6F", "element-string-serialized", "hex=" + last.hex);
      } else if (action.op === "saveContainerDeser") {
        assert((last.count ?? 0) >= 3, "container-deser-count", "count=" + last.count);
        const files = (last.files ?? []).map((f) => f.name);
        assert(files.includes("Greeting") && files.includes("data.json") && files.includes("logo.png"), "container-deser-files", "files=" + JSON.stringify(files));
      } else if (action.op === "saveContainerRaw") {
        assert(last.count === 1, "container-raw-one", "count=" + last.count);
        assert((last.files ?? [])[0]?.name?.endsWith(".resources") === true, "container-raw-name", JSON.stringify(last.files));
      }
      return;
    }
    if (action.op === "resetDialogs") {
      assert(last.ok === true, "reset-dialogs-restores-originals", JSON.stringify(last));
      assert(last.textOk === true && last.imageOk === true, "reset-dialogs-both-kinds", JSON.stringify(last));
      return;
    }
    if (action.op === "createBitmap" || action.op === "createImageList" || action.op === "editImageListEmpty") {
      if (!st.loaded) {
        assert(last.ok === false, "resource-edit-requires-loaded", "last.ok=" + last.ok);
        return;
      }
      if (action.op === "createBitmap") {
        if (snap.resourceElements.length === 0) {
          assert(last.ok === false, "create-bitmap-needs-resource", JSON.stringify(last));
          return;
        }
        assert(last.ok === true, "create-bitmap-ok", JSON.stringify(last));
        const bmp = snap.resourceElements.find((e) => e.name === "icon.bmp");
        assert(bmp?.type === "SerializedType" && bmp.typeName.includes("System.Drawing.Bitmap"), "bitmap-serialized-image", JSON.stringify(bmp));
        st.dirty = true;
      } else if (action.op === "createImageList") {
        if (snap.resourceElements.length === 0) {
          assert(last.ok === false, "create-imagelist-needs-resource", JSON.stringify(last));
          return;
        }
        assert(last.ok === true, "create-imagelist-ok", JSON.stringify(last));
        const list = snap.resourceElements.find((e) => e.name === "tear.ImageList");
        assert(list?.type === "SerializedType" && list.typeName.includes("System.Windows.Forms.ImageListStreamer"), "imagelist-serialized", JSON.stringify(list));
        st.hasImageList = true;
        st.dirty = true;
      } else {
        const hasList = snap.resourceElements.some((e) => e.name === "tear.ImageList");
        if (!hasList) {
          assert(last.ok === false, "edit-imagelist-missing", JSON.stringify(last));
        } else {
          assert(last.canSave === false, "empty-imagelist-rejected", "canSave=" + last.canSave);
          assert(last.built === false, "empty-imagelist-not-built", "built=" + last.built);
        }
      }
      return;
    }
  },
  check(w) {
    const snap = w.snapshots.app;
    assert(snap.assemblyCount >= 0 && snap.assemblyCount <= 1, "assembly-count-range", "count=" + snap.assemblyCount);
    if (!w.state.loaded) assert(snap.assemblyCount === 0, "unloaded-count-zero", "count=" + snap.assemblyCount);
    w.collect(w.state.loaded ? (snap.dirty ? "dirty" : "clean") : "unloaded");
  },
});
