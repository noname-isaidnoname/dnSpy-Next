import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

type Act =
  | { op: "reset" }
  | { op: "setBgImages"; id: string; images: string[] }
  | { op: "setBgField"; id: string; field: string; value: any }
  | { op: "setField"; field: string; value: any }
  | { op: "save" }
  | { op: "reload" }
  | { op: "configureBg" }
  | { op: "themeReset" }
  | { op: "showAll"; value: boolean }
  | { op: "applyTheme"; value: string };

type ProfileSnap = {
  id: string;
  enabled: boolean;
  stretch: string;
  placement: string;
  opacity: number;
  zoom: number;
  random: boolean;
  images: string[];
};

type Snap = {
  ok: boolean;
  theme?: string;
  uiFontFamily?: string;
  uiFontSize?: number;
  useMemoryMappedIO?: boolean;
  outputTabSize?: number;
  outputZoom?: number;
  replVbZoom?: number;
  replShowZoomControl?: boolean;
  disassemblerShowCode?: boolean;
  disassemblerOpenNewTab?: boolean;
  disassemblerMasmUppercaseMnemonics?: boolean;
  showAllThemes?: boolean;
  backgroundProfiles?: ProfileSnap[];
  themeId?: string;
  kind?: string;
  isHighContrast?: boolean;
  visibleThemes?: string[];
  highContrastExists?: boolean;
  windowBackground?: string;
  textPrimary?: string;
  targets?: Record<string, string | null>;
  lastLoadError?: string | null;
};

interface State {
  curImages: number;
  curEnabled: boolean;
  curStretch: string;
  curPlacement: string;
  curOpacity: number;
  curUiFont: string;
  curShowAll: boolean;
  curTheme: string;
  savedImages: number;
  savedEnabled: boolean;
  savedStretch: string;
  savedPlacement: string;
  savedOpacity: number;
  savedUiFont: string;
  savedShowAll: boolean;
  savedTheme: string;
  appliedHighContrast: boolean;
}

const defaultState = (): State => ({
  curImages: 0,
  curEnabled: true,
  curStretch: "None",
  curPlacement: "BottomRight",
  curOpacity: 0.35,
  curUiFont: "Inter, DejaVu Sans, Liberation Sans, sans-serif",
  curShowAll: false,
  curTheme: "Dark",
  savedImages: 0,
  savedEnabled: true,
  savedStretch: "None",
  savedPlacement: "BottomRight",
  savedOpacity: 0.35,
  savedUiFont: "Inter, DejaVu Sans, Liberation Sans, sans-serif",
  savedShowAll: false,
  savedTheme: "Dark",
  appliedHighContrast: false,
});

const settingsHost = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "settingsReset", profile: "theme-bg" });
    if (!reply.ok) throw new Error("settings reset failed: " + JSON.stringify(reply));
    await h.request({ op: "themeReset" });
    return { harness: h };
  },
  async act(app, action) {
    const h = app.harness;
    let reply: any;
    switch (action.op) {
      case "reset": reply = await h.request({ op: "settingsReset", profile: "theme-bg" }); break;
      case "setBgImages": reply = await h.request({ op: "backgroundSetImages", profile: "theme-bg", id: action.id, images: action.images }); break;
      case "setBgField": reply = await h.request({ op: "backgroundSetField", profile: "theme-bg", id: action.id, field: action.field, value: action.value }); break;
      case "setField": reply = await h.request({ op: "settingsSet", profile: "theme-bg", field: action.field, value: action.value }); break;
      case "save": reply = await h.request({ op: "settingsSave", profile: "theme-bg" }); break;
      case "reload": reply = await h.request({ op: "settingsReload", profile: "theme-bg" }); break;
      case "configureBg": reply = await h.request({ op: "backgroundConfigure", profile: "theme-bg" }); break;
      case "themeReset": reply = await h.request({ op: "themeReset" }); break;
      case "showAll": reply = await h.request({ op: "themeSetShowAll", value: action.value }); break;
      case "applyTheme": reply = await h.request({ op: "themeApply", value: action.value }); break;
      default: throw new Error("unknown action");
    }
    if (!reply.ok) throw new Error("action failed: " + JSON.stringify(action) + " -> " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "settingsSnapshot", profile: "theme-bg" })) as Snap,
});

function profile(snap: Snap | undefined, id: string): ProfileSnap {
  const found = snap?.backgroundProfiles?.find(p => p.id === id);
  if (!found) throw new Error("profile missing " + id);
  return found;
}

export default test<Act, State, { settings: typeof settingsHost }>({
  id: "settings-theme-background",
  maxSteps: 14,
  hosts: { settings: settingsHost },
  state: defaultState,
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "setBgImages", id: "CodeEditor", images: ["red", "blue"] }, 3),
      choice<Act>({ op: "setBgField", id: "CodeEditor", field: "enabled", value: true }, 2),
      choice<Act>({ op: "setBgField", id: "CodeEditor", field: "enabled", value: false }, 1),
      choice<Act>({ op: "setBgField", id: "CodeEditor", field: "stretch", value: "Fill" }, 2),
      choice<Act>({ op: "setBgField", id: "CodeEditor", field: "placement", value: "TopLeft" }, 2),
      choice<Act>({ op: "setBgField", id: "CodeEditor", field: "opacity", value: 0.75 }, 2),
      choice<Act>({ op: "configureBg" }, 2),
      choice<Act>({ op: "setField", field: "showAllThemes", value: true }, 2),
      choice<Act>({ op: "showAll", value: true }, 2),
      choice<Act>({ op: "applyTheme", value: "HighContrast" }, 2),
      choice<Act>({ op: "showAll", value: false }, 1),
      choice<Act>({ op: "setField", field: "theme", value: "HighContrast" }, 1),
      choice<Act>({ op: "setField", field: "uiFontFamily", value: "DejaVu Sans" }, 2),
      choice<Act>({ op: "setField", field: "uiFontSize", value: 15 }, 1),
      choice<Act>({ op: "setField", field: "outputTabSize", value: 8 }, 1),
      choice<Act>({ op: "setField", field: "outputZoom", value: 140 }, 1),
      choice<Act>({ op: "setField", field: "replVbZoom", value: 150 }, 1),
      choice<Act>({ op: "setField", field: "disassemblerShowCode", value: false }, 1),
      choice<Act>({ op: "setField", field: "disassemblerOpenNewTab", value: false }, 1),
      choice<Act>({ op: "setField", field: "disassemblerMasmUppercaseMnemonics", value: true }, 1),
      choice<Act>({ op: "save" }, 2),
      choice<Act>({ op: "reload" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.settings.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "reset") {
      Object.assign(w.state, defaultState());
      assert(profile(snap, "CodeEditor").images.length === 0, "reset-codeeditor-images-empty", JSON.stringify(profile(snap, "CodeEditor")));
    } else if (action.op === "setBgImages") {
      const p = profile(snap, action.id);
      assert(p.images.length === 2, "set-bg-images-count", JSON.stringify(p.images));
      if (action.id === "CodeEditor") w.state.curImages = p.images.length;
    } else if (action.op === "setBgField") {
      const p = profile(snap, action.id);
      if (action.field === "stretch") { assert(p.stretch === action.value, "bg-stretch", p.stretch); if (action.id === "CodeEditor") w.state.curStretch = p.stretch; }
      else if (action.field === "placement") { assert(p.placement === action.value, "bg-placement", p.placement); if (action.id === "CodeEditor") w.state.curPlacement = p.placement; }
      else if (action.field === "opacity") { assert(Math.abs(p.opacity - action.value) < 0.0001, "bg-opacity", String(p.opacity)); if (action.id === "CodeEditor") w.state.curOpacity = p.opacity; }
      else if (action.field === "enabled") {
        assert(p.enabled === action.value, "bg-enabled", String(p.enabled));
        if (action.id === "CodeEditor") w.state.curEnabled = p.enabled;
      }
    } else if (action.op === "setField") {
      if (action.field === "theme") { assert(snap.theme === action.value, "theme-set", String(snap.theme)); w.state.curTheme = action.value; }
      else if (action.field === "showAllThemes") { assert(snap.showAllThemes === action.value, "show-all-persisted", String(snap.showAllThemes)); w.state.curShowAll = action.value; }
      else if (action.field === "uiFontFamily") { assert(snap.uiFontFamily === action.value, "ui-font-family", String(snap.uiFontFamily)); w.state.curUiFont = action.value; }
      else if (action.field === "uiFontSize") assert(snap.uiFontSize === action.value, "ui-font-size", String(snap.uiFontSize));
      else if (action.field === "outputTabSize") assert(snap.outputTabSize === action.value, "output-tab-size", String(snap.outputTabSize));
      else if (action.field === "outputZoom") assert(snap.outputZoom === action.value, "output-zoom", String(snap.outputZoom));
      else if (action.field === "replVbZoom") assert(snap.replVbZoom === action.value, "repl-vb-zoom", String(snap.replVbZoom));
      else if (action.field === "disassemblerShowCode") assert(snap.disassemblerShowCode === action.value, "disassembler-show-code", String(snap.disassemblerShowCode));
      else if (action.field === "disassemblerOpenNewTab") assert(snap.disassemblerOpenNewTab === action.value, "disassembler-open-tab", String(snap.disassemblerOpenNewTab));
      else if (action.field === "disassemblerMasmUppercaseMnemonics") assert(snap.disassemblerMasmUppercaseMnemonics === action.value, "disassembler-masm-upper", String(snap.disassemblerMasmUppercaseMnemonics));
    } else if (action.op === "themeReset") {
      assert(snap.highContrastExists === true, "high-contrast-exists", JSON.stringify(snap));
      assert(snap.kind === "Dark" && snap.showAllThemes === false, "theme-reset-dark", JSON.stringify(snap));
      assert(!snap.visibleThemes?.includes("HighContrast"), "hc-hidden-by-default", JSON.stringify(snap.visibleThemes));
      w.state.appliedHighContrast = false;
    } else if (action.op === "showAll") {
      assert(snap.showAllThemes === action.value, "show-all-theme-snapshot", String(snap.showAllThemes));
      if (action.value && !w.state.appliedHighContrast)
        assert(!!snap.visibleThemes?.includes("HighContrast"), "hc-visible-when-show-all", JSON.stringify(snap.visibleThemes));
      if (!action.value && snap.kind !== "HighContrast")
        assert(!snap.visibleThemes?.includes("HighContrast"), "hc-hidden-again", JSON.stringify(snap.visibleThemes));
    } else if (action.op === "applyTheme") {
      if (action.value === "HighContrast") {
        assert(snap.kind === "HighContrast" && snap.isHighContrast === true, "hc-applied", JSON.stringify(snap));
        assert(snap.windowBackground !== snap.textPrimary, "hc-contrast-different", snap.windowBackground + " vs " + snap.textPrimary);
        w.state.appliedHighContrast = true;
      }
    } else if (action.op === "configureBg") {
      const active = w.state.curEnabled && w.state.curImages > 0;
      assert(active ? !!snap.targets?.CodeEditor : !snap.targets?.CodeEditor, "bg-codeeditor-active", JSON.stringify(snap.targets));
    } else if (action.op === "save") {
      const p = profile(snap, "CodeEditor");
      assert(p.images.length === w.state.curImages, "save-bg-images", JSON.stringify(p.images));
      assert(p.stretch === w.state.curStretch, "save-bg-stretch", p.stretch);
      assert(p.placement === w.state.curPlacement, "save-bg-placement", p.placement);
      assert(Math.abs(p.opacity - w.state.curOpacity) < 0.0001, "save-bg-opacity", String(p.opacity));
      assert(snap.uiFontFamily === w.state.curUiFont, "save-ui-font", String(snap.uiFontFamily));
      assert(snap.showAllThemes === w.state.curShowAll, "save-show-all", String(snap.showAllThemes));
      assert(snap.theme === w.state.curTheme, "save-theme", String(snap.theme));
      w.state.savedImages = p.images.length;
      w.state.savedEnabled = p.enabled;
      w.state.savedStretch = p.stretch;
      w.state.savedPlacement = p.placement;
      w.state.savedOpacity = p.opacity;
      w.state.savedUiFont = snap.uiFontFamily ?? "";
      w.state.savedShowAll = snap.showAllThemes ?? false;
      w.state.savedTheme = snap.theme ?? "Dark";
    } else if (action.op === "reload") {
      assert(snap.lastLoadError === null || snap.lastLoadError === undefined, "reload-no-error", String(snap.lastLoadError));
      const p = profile(snap, "CodeEditor");
      assert(p.images.length === w.state.savedImages, "reload-bg-images", JSON.stringify(p.images));
      assert(p.stretch === w.state.savedStretch, "reload-bg-stretch", p.stretch);
      assert(p.placement === w.state.savedPlacement, "reload-bg-placement", p.placement);
      assert(Math.abs(p.opacity - w.state.savedOpacity) < 0.0001, "reload-bg-opacity", String(p.opacity));
      assert(snap.uiFontFamily === w.state.savedUiFont, "reload-ui-font", String(snap.uiFontFamily));
      assert(snap.showAllThemes === w.state.savedShowAll, "reload-show-all", String(snap.showAllThemes));
      assert(snap.theme === w.state.savedTheme, "reload-theme", String(snap.theme));
      // A successful reload replaces the in-memory model with persisted values.
      w.state.curImages = p.images.length;
      w.state.curEnabled = p.enabled;
      w.state.curStretch = p.stretch;
      w.state.curPlacement = p.placement;
      w.state.curOpacity = p.opacity;
      w.state.curUiFont = snap.uiFontFamily ?? w.state.curUiFont;
      w.state.curShowAll = snap.showAllThemes ?? w.state.curShowAll;
      w.state.curTheme = snap.theme ?? w.state.curTheme;
    }
  },
  check(w) {
    const snap = w.snapshots.settings;
    assert(snap.ok === true, "settings-ok");
    const p = profile(snap, "CodeEditor");
    assert(p.id === "CodeEditor", "profile-id", p.id);
    w.collect(p.enabled ? "bg-enabled" : "bg-disabled");
  },
});
