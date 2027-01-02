import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Resource/BAML/merge parity flows driven through the real MainWindowViewModel in
// tests/DnSpy.App.TearHost: ImageList dimension scaling, BAML disassembly language/save
// semantics, multi-module resource editing/saving and durable merge warnings.
type Act =
  | { op: "reset" }
  | { op: "disassembleOn" }
  | { op: "disassembleOff" }
  | { op: "openBaml" }
  | { op: "openExtraBaml" }
  | { op: "toggle" }
  | { op: "makeDirty" }
  | { op: "inlineSave" }
  | { op: "codeSave" }
  | { op: "createScaled" }
  | { op: "editExtra" }
  | { op: "saveExtraRaw" }
  | { op: "mergeWarnings" };

type ElementSnap = { name: string; type: string; typeName: string; value?: string };
type ImageListSnap = {
  frameCount: number;
  width: number;
  height: number;
  frame0: number[];
  frame1Left: number[];
  frame1Right: number[];
};
type Snap = {
  ok: boolean;
  assemblyCount: number;
  dirty: boolean;
  resourceElements: ElementSnap[];
  extraElements: ElementSnap[];
  imageList: ImageListSnap | null;
  bamlOpen: boolean;
  bamlDisassemble: boolean;
  bamlLanguage: string;
  bamlModified: boolean;
  bamlRawHex: string;
  bamlTextHasUi: boolean;
  bamlTextHasExtra: boolean;
  savedHex: string;
  savedTextHasMutation: boolean;
  outputDupWarnings: string[];
  outputDump: string[];
  status: string;
  last: { action?: string; ok?: boolean; module?: string };
};

type DocKey = "none" | "ui" | "extra";
interface State {
  loaded: boolean;
  setting: boolean;
  active: DocKey;
  uiOpen: boolean;
  uiDis: boolean;
  uiMod: boolean;
  extraOpen: boolean;
  extraDis: boolean;
  extraMod: boolean;
  extraEdited: boolean;
  scaledCreated: boolean;
  mergeWarned: boolean;
}

const app = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "rmReset" });
    if (!reply.ok) throw new Error("rmReset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(hostApp, action) {
    const map: Record<string, string> = {
      reset: "rmReset",
      openBaml: "rmOpenBaml",
      openExtraBaml: "rmOpenExtraBaml",
      toggle: "rmToggleDisassemble",
      makeDirty: "rmMakeDirty",
      inlineSave: "rmInlineSave",
      codeSave: "rmCodeSave",
      createScaled: "rmCreateScaledImageList",
      editExtra: "rmEditExtraResource",
      saveExtraRaw: "rmSaveExtraRaw",
      mergeWarnings: "rmMergeWarnings",
    };
    const req: Record<string, unknown> =
      action.op === "disassembleOn"
        ? { op: "rmSetDisassemble", value: true }
        : action.op === "disassembleOff"
          ? { op: "rmSetDisassemble", value: false }
          : { op: map[action.op] };
    const reply = await hostApp.harness.request(req);
    if (!reply.ok) throw new Error("rm action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (hostApp) => (await hostApp.harness.request({ op: "rmSnapshot" })) as Snap,
});

function closeAllDocs(st: State) {
  st.active = "none";
  st.uiOpen = false;
  st.uiDis = false;
  st.uiMod = false;
  st.extraOpen = false;
  st.extraDis = false;
  st.extraMod = false;
}

function activeDoc(st: State): { open: boolean; dis: boolean; mod: boolean } {
  if (st.active === "ui") return { open: st.uiOpen, dis: st.uiDis, mod: st.uiMod };
  if (st.active === "extra") return { open: st.extraOpen, dis: st.extraDis, mod: st.extraMod };
  return { open: false, dis: false, mod: false };
}

function assertActiveDoc(snap: Snap, st: State, prefix: string) {
  const doc = activeDoc(st);
  assert(snap.bamlOpen === doc.open, prefix + "-open", "open=" + snap.bamlOpen + " expected=" + doc.open);
  if (!doc.open) return;
  assert(snap.bamlDisassemble === doc.dis, prefix + "-disassemble", "dis=" + snap.bamlDisassemble + " expected=" + doc.dis);
  assert(snap.bamlLanguage === (doc.dis ? "Text" : "Xml"), prefix + "-language", "lang=" + snap.bamlLanguage);
  assert(snap.bamlModified === doc.mod, prefix + "-modified", "modified=" + snap.bamlModified + " expected=" + doc.mod);
  assert(snap.bamlRawHex.length > 0, prefix + "-raw-bytes", "raw=" + snap.bamlRawHex.length);
  if (st.active === "ui") assert(snap.bamlTextHasUi === true, prefix + "-ui-text", "hasUi=" + snap.bamlTextHasUi);
  if (st.active === "extra") assert(snap.bamlTextHasExtra === true, prefix + "-extra-text", "hasExtra=" + snap.bamlTextHasExtra);
}

export default test<Act, State, { app: typeof app }>({
  id: "resources-baml-merge-parity",
  maxSteps: 12,
  hosts: { app },
  state: () => ({
    loaded: true,
    setting: false,
    active: "none",
    uiOpen: false,
    uiDis: false,
    uiMod: false,
    extraOpen: false,
    extraDis: false,
    extraMod: false,
    extraEdited: false,
    scaledCreated: false,
    mergeWarned: false,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "disassembleOn" }, 2),
      choice<Act>({ op: "disassembleOff" }, 1),
      choice<Act>({ op: "openBaml" }, 3),
      choice<Act>({ op: "openExtraBaml" }, 2),
      choice<Act>({ op: "toggle" }, 2),
      choice<Act>({ op: "makeDirty" }, 2),
      choice<Act>({ op: "inlineSave" }, 3),
      choice<Act>({ op: "codeSave" }, 2),
      choice<Act>({ op: "createScaled" }, 2),
      choice<Act>({ op: "editExtra" }, 2),
      choice<Act>({ op: "saveExtraRaw" }, 1),
      choice<Act>({ op: "mergeWarnings" }, 2),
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
    if (action.op === "reset") {
      st.loaded = true;
      st.setting = false;
      closeAllDocs(st);
      st.extraEdited = false;
      st.scaledCreated = false;
      st.mergeWarned = false;
      assert(snap.bamlOpen === false, "reset-baml-closed", "bamlOpen=" + snap.bamlOpen);
      assert(snap.extraElements[0]?.value === "tear-extra-1", "reset-extra-value", JSON.stringify(snap.extraElements));
      assert(snap.imageList === null, "reset-no-imagelist", JSON.stringify(snap.imageList));
      assert(snap.outputDupWarnings.length === 0, "reset-no-warnings", JSON.stringify(snap.outputDupWarnings));
      return;
    }
    if (action.op === "disassembleOn" || action.op === "disassembleOff") {
      const value = action.op === "disassembleOn";
      const changed = st.setting !== value;
      st.setting = value;
      if (changed) {
        if (st.uiOpen) { st.uiDis = value; st.uiMod = false; }
        if (st.extraOpen) { st.extraDis = value; st.extraMod = false; }
      }
      assertActiveDoc(snap, st, "settings");
      return;
    }
    if (action.op === "openBaml") {
      if (!st.uiOpen) { st.uiOpen = true; st.uiDis = st.setting; st.uiMod = false; }
      st.active = "ui";
      assertActiveDoc(snap, st, "open-ui");
      return;
    }
    if (action.op === "openExtraBaml") {
      if (!st.extraOpen) { st.extraOpen = true; st.extraDis = st.setting; st.extraMod = false; }
      st.active = "extra";
      assertActiveDoc(snap, st, "open-extra");
      return;
    }
    if (action.op === "toggle") {
      if (st.active === "ui") { st.uiDis = !st.uiDis; st.uiMod = false; }
      else if (st.active === "extra") { st.extraDis = !st.extraDis; st.extraMod = false; }
      assertActiveDoc(snap, st, "toggle");
      return;
    }
    if (action.op === "makeDirty") {
      if (st.active === "none") {
        assert(last.ok === false, "make-dirty-needs-doc", JSON.stringify(last));
        assertActiveDoc(snap, st, "make-dirty");
        return;
      }
      if (st.active === "ui") st.uiMod = true;
      else st.extraMod = true;
      assert(last.ok === true, "make-dirty-ok", JSON.stringify(last));
      assertActiveDoc(snap, st, "make-dirty");
      return;
    }
    if (action.op === "inlineSave" || action.op === "codeSave") {
      if (st.active === "none") {
        assert(last.ok === false, action.op + "-needs-doc", JSON.stringify(last));
        return;
      }
      assert(last.ok === true, action.op + "-ok", JSON.stringify(last));
      assert(snap.savedHex.length > 0, action.op + "-saved-bytes", "len=" + snap.savedHex.length);
      const doc = activeDoc(st);
      if (doc.dis) {
        assert(snap.savedHex === snap.bamlRawHex, action.op + "-raw-baml-payload", "saved=" + snap.savedHex.slice(0, 32) + " raw=" + snap.bamlRawHex.slice(0, 32));
        assert(snap.savedTextHasMutation === false, action.op + "-raw-not-disasm-text", "hasMutation=" + snap.savedTextHasMutation);
      } else {
        if (doc.mod)
          assert(snap.savedTextHasMutation === true, action.op + "-xaml-text-content", "hasMutation=" + snap.savedTextHasMutation);
        if (st.active === "ui") st.uiMod = false;
        else st.extraMod = false;
      }
      assertActiveDoc(snap, st, action.op);
      return;
    }
    if (action.op === "createScaled") {
      assert(last.ok === true, "create-scaled-ok", JSON.stringify(last));
      st.scaledCreated = true;
      closeAllDocs(st);
      assert(snap.imageList !== null, "create-scaled-present", JSON.stringify(snap.resourceElements));
      const il = snap.imageList!;
      assert(il.frameCount === 2 && il.width === 16 && il.height === 16, "create-scaled-shape", JSON.stringify(il));
      assert(il.frame0.join(",") === "10,20,30,255", "create-scaled-small-frame", JSON.stringify(il.frame0));
      assert(il.frame1Left.join(",") === "0,0,200,255", "create-scaled-wide-left", JSON.stringify(il.frame1Left));
      assert(il.frame1Right.join(",") === "0,200,0,255", "create-scaled-wide-right", JSON.stringify(il.frame1Right));
      assert(snap.resourceElements.some((e) => e.name === "rm.ImageList" && e.typeName.includes("ImageListStreamer")), "create-scaled-element", JSON.stringify(snap.resourceElements));
      return;
    }
    if (action.op === "editExtra") {
      assert(last.ok === true, "edit-extra-ok", JSON.stringify(last));
      assert(last.module === "Extra.netmodule", "edit-extra-module", JSON.stringify(last));
      st.extraEdited = true;
      closeAllDocs(st);
      assert(snap.extraElements[0]?.value === "tear-extra-2", "edit-extra-value", JSON.stringify(snap.extraElements));
      return;
    }
    if (action.op === "saveExtraRaw") {
      assert(last.ok === true, "save-extra-raw-ok", JSON.stringify(last));
      return;
    }
    if (action.op === "mergeWarnings") {
      assert(last.ok === true, "merge-warnings-ok", JSON.stringify(last));
      st.mergeWarned = true;
      closeAllDocs(st);
      assert(snap.outputDupWarnings.length >= 1, "merge-warnings-output", JSON.stringify(snap.outputDupWarnings));
      assert(snap.outputDupWarnings.some((m) => m.includes("dup.bin")), "merge-warnings-duplicate-name", JSON.stringify(snap.outputDupWarnings));
      return;
    }
  },
  check(w) {
    const snap = w.snapshots.app;
    assert(snap.assemblyCount === 1, "assembly-count-one", "count=" + snap.assemblyCount);
    assertActiveDoc(snap, w.state, "check");
    if (w.state.scaledCreated) {
      assert(snap.imageList !== null, "check-imagelist-present", "imageList=null");
    }
    const doc = activeDoc(w.state);
    w.collect(w.state.active === "none" ? "closed" : doc.dis ? "disassembled" : "xaml");
  },
});
