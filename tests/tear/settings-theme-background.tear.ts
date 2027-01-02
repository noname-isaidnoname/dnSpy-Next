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
  | { op: "applyTheme"; value: string }
  | { op: "applyConfigured"; theme: string; showAll: boolean }
  | { op: "setSystemHighContrast"; value: boolean | null }
  | { op: "cultureApply"; code: string; systemCulture?: string };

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
  backgroundApplyHex?: boolean;
  backgroundApplyHexViewer?: boolean;
  codeEditorHorizontalScrollBarVisibility?: number;
  codeEditorVerticalScrollBarVisibility?: number;
  codeEditorVbHorizontalScrollBarVisibility?: number;
  codeEditorVbVerticalScrollBarVisibility?: number;
  textViewerHorizontalScrollBarVisibility?: number;
  textViewerVerticalScrollBarVisibility?: number;
  outputHorizontalScrollBar?: boolean;
  outputVerticalScrollBar?: boolean;
  replHorizontalScrollBar?: boolean;
  replVerticalScrollBar?: boolean;
  themeId?: string;
  configuredThemeId?: string;
  kind?: string;
  isHighContrast?: boolean;
  osHighContrast?: boolean;
  systemHighContrast?: boolean | null;
  visibleThemes?: string[];
  highContrastExists?: boolean;
  windowBackground?: string;
  textPrimary?: string;
  currentCode?: string;
  resolvedCode?: string;
  menuEdit?: string;
  availableCodes?: string[];
  cultureName?: string;
  targets?: Record<string, string | null>;
  hexEditorMainEnabled?: boolean;
  hexEditorMemoryEnabled?: boolean;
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
  curHexImages: number;
  curHexEnabled: boolean;
  curApplyHexMain: boolean;
  curApplyHexMemory: boolean;
  savedImages: number;
  savedEnabled: boolean;
  savedStretch: string;
  savedPlacement: string;
  savedOpacity: number;
  savedUiFont: string;
  savedShowAll: boolean;
  savedTheme: string;
  savedHexImages: number;
  savedHexEnabled: boolean;
  savedApplyHexMain: boolean;
  savedApplyHexMemory: boolean;
  curCodeEditorHVis: number;
  curCodeEditorVVis: number;
  curCodeEditorVbHVis: number;
  curCodeEditorVbVVis: number;
  curTextViewerHVis: number;
  curTextViewerVVis: number;
  curOutputHScroll: boolean;
  curOutputVScroll: boolean;
  curReplHScroll: boolean;
  curReplVScroll: boolean;
  savedCodeEditorHVis: number;
  savedCodeEditorVVis: number;
  savedCodeEditorVbHVis: number;
  savedCodeEditorVbVVis: number;
  savedTextViewerHVis: number;
  savedTextViewerVVis: number;
  savedOutputHScroll: boolean;
  savedOutputVScroll: boolean;
  savedReplHScroll: boolean;
  savedReplVScroll: boolean;
  curSystemHighContrast: boolean | null;
  curConfiguredTheme: string;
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
  curHexImages: 0,
  curHexEnabled: true,
  curApplyHexMain: false,
  curApplyHexMemory: true,
  savedImages: 0,
  savedEnabled: true,
  savedStretch: "None",
  savedPlacement: "BottomRight",
  savedOpacity: 0.35,
  savedUiFont: "Inter, DejaVu Sans, Liberation Sans, sans-serif",
  savedShowAll: false,
  savedTheme: "Dark",
  savedHexImages: 0,
  savedHexEnabled: true,
  savedApplyHexMain: false,
  savedApplyHexMemory: true,
  curCodeEditorHVis: 0,
  curCodeEditorVVis: 0,
  curCodeEditorVbHVis: 0,
  curCodeEditorVbVVis: 0,
  curTextViewerHVis: 0,
  curTextViewerVVis: 0,
  curOutputHScroll: true,
  curOutputVScroll: true,
  curReplHScroll: true,
  curReplVScroll: true,
  savedCodeEditorHVis: 0,
  savedCodeEditorVVis: 0,
  savedCodeEditorVbHVis: 0,
  savedCodeEditorVbVVis: 0,
  savedTextViewerHVis: 0,
  savedTextViewerVVis: 0,
  savedOutputHScroll: true,
  savedOutputVScroll: true,
  savedReplHScroll: true,
  savedReplVScroll: true,
  curSystemHighContrast: null,
  curConfiguredTheme: "Dark",
  appliedHighContrast: false,
});

const settingsHost = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "settingsReset", profile: "theme-bg" });
    if (!reply.ok) throw new Error("settings reset failed: " + JSON.stringify(reply));
    await h.request({ op: "themeReset" });
    await h.request({ op: "cultureApply", code: "en" });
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
      case "applyConfigured": reply = await h.request({ op: "themeApplyConfigured", theme: action.theme, showAll: action.showAll }); break;
      case "setSystemHighContrast": reply = await h.request({ op: "themeSetSystemHighContrast", value: action.value }); break;
      case "cultureApply": reply = await h.request({ op: "cultureApply", code: action.code, ...(action.systemCulture !== undefined ? { systemCulture: action.systemCulture } : {}) }); break;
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
  maxSteps: 18,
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
      choice<Act>({ op: "applyConfigured", theme: "Light", showAll: false }, 1),
      choice<Act>({ op: "applyConfigured", theme: "HighContrast", showAll: true }, 1),
      choice<Act>({ op: "setSystemHighContrast", value: true }, 2),
      choice<Act>({ op: "setSystemHighContrast", value: false }, 2),
      choice<Act>({ op: "cultureApply", code: "en" }, 1),
      choice<Act>({ op: "cultureApply", code: "de" }, 1),
      choice<Act>({ op: "cultureApply", code: "", systemCulture: "de-DE" }, 2),
      choice<Act>({ op: "cultureApply", code: "", systemCulture: "en-US" }, 1),
      choice<Act>({ op: "setField", field: "codeEditorHorizontalScrollBarVisibility", value: 1 }, 1),
      choice<Act>({ op: "setField", field: "codeEditorVerticalScrollBarVisibility", value: 2 }, 1),
      choice<Act>({ op: "setField", field: "codeEditorVbHorizontalScrollBarVisibility", value: 1 }, 1),
      choice<Act>({ op: "setField", field: "codeEditorVbVerticalScrollBarVisibility", value: 2 }, 1),
      choice<Act>({ op: "setField", field: "textViewerHorizontalScrollBarVisibility", value: 1 }, 1),
      choice<Act>({ op: "setField", field: "textViewerVerticalScrollBarVisibility", value: 2 }, 1),
      choice<Act>({ op: "setField", field: "outputHorizontalScrollBar", value: false }, 1),
      choice<Act>({ op: "setField", field: "replVerticalScrollBar", value: false }, 1),
      choice<Act>({ op: "setField", field: "theme", value: "HighContrast" }, 1),
      choice<Act>({ op: "setField", field: "uiFontFamily", value: "DejaVu Sans" }, 2),
      choice<Act>({ op: "setField", field: "uiFontSize", value: 15 }, 1),
      choice<Act>({ op: "setBgImages", id: "Hex Editor", images: ["red"] }, 2),
      choice<Act>({ op: "setBgField", id: "Hex Editor", field: "enabled", value: true }, 1),
      choice<Act>({ op: "setBgField", id: "Hex Editor", field: "enabled", value: false }, 1),
      choice<Act>({ op: "setField", field: "backgroundApplyHex", value: true }, 2),
      choice<Act>({ op: "setField", field: "backgroundApplyHex", value: false }, 1),
      choice<Act>({ op: "setField", field: "backgroundApplyHexViewer", value: false }, 2),
      choice<Act>({ op: "setField", field: "backgroundApplyHexViewer", value: true }, 1),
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
      const systemHc = w.state.curSystemHighContrast;
      const configuredTheme = w.state.curConfiguredTheme;
      Object.assign(w.state, defaultState());
      w.state.curSystemHighContrast = systemHc;
      w.state.curConfiguredTheme = configuredTheme;
      assert(profile(snap, "CodeEditor").images.length === 0, "reset-codeeditor-images-empty", JSON.stringify(profile(snap, "CodeEditor")));
    } else if (action.op === "setBgImages") {
      const p = profile(snap, action.id);
      if (action.id === "Hex Editor") {
        assert(p.images.length === 1, "set-bg-hex-images-count", JSON.stringify(p.images));
        w.state.curHexImages = p.images.length;
      } else {
        assert(p.images.length === 2, "set-bg-images-count", JSON.stringify(p.images));
        if (action.id === "CodeEditor") w.state.curImages = p.images.length;
      }
    } else if (action.op === "setBgField") {
      const p = profile(snap, action.id);
      if (action.field === "stretch") { assert(p.stretch === action.value, "bg-stretch", p.stretch); if (action.id === "CodeEditor") w.state.curStretch = p.stretch; }
      else if (action.field === "placement") { assert(p.placement === action.value, "bg-placement", p.placement); if (action.id === "CodeEditor") w.state.curPlacement = p.placement; }
      else if (action.field === "opacity") { assert(Math.abs(p.opacity - action.value) < 0.0001, "bg-opacity", String(p.opacity)); if (action.id === "CodeEditor") w.state.curOpacity = p.opacity; }
      else if (action.field === "enabled") {
        assert(p.enabled === action.value, "bg-enabled", String(p.enabled));
        if (action.id === "CodeEditor") w.state.curEnabled = p.enabled;
        if (action.id === "Hex Editor") w.state.curHexEnabled = p.enabled;
      }
    } else if (action.op === "setField") {
      if (action.field === "theme") { assert(snap.theme === action.value, "theme-set", String(snap.theme)); w.state.curTheme = action.value; }
      else if (action.field === "showAllThemes") { assert(snap.showAllThemes === action.value, "show-all-persisted", String(snap.showAllThemes)); w.state.curShowAll = action.value; }
      else if (action.field === "uiFontFamily") { assert(snap.uiFontFamily === action.value, "ui-font-family", String(snap.uiFontFamily)); w.state.curUiFont = action.value; }
      else if (action.field === "uiFontSize") assert(snap.uiFontSize === action.value, "ui-font-size", String(snap.uiFontSize));
      else if (action.field === "backgroundApplyHex") { assert(snap.backgroundApplyHex === action.value, "background-apply-hex", String(snap.backgroundApplyHex)); w.state.curApplyHexMain = action.value; }
      else if (action.field === "backgroundApplyHexViewer") { assert(snap.backgroundApplyHexViewer === action.value, "background-apply-hex-viewer", String(snap.backgroundApplyHexViewer)); w.state.curApplyHexMemory = action.value; }
      else if (action.field === "codeEditorHorizontalScrollBarVisibility") { assert(snap.codeEditorHorizontalScrollBarVisibility === action.value, "scroll-code-h", String(snap.codeEditorHorizontalScrollBarVisibility)); w.state.curCodeEditorHVis = action.value; }
      else if (action.field === "codeEditorVerticalScrollBarVisibility") { assert(snap.codeEditorVerticalScrollBarVisibility === action.value, "scroll-code-v", String(snap.codeEditorVerticalScrollBarVisibility)); w.state.curCodeEditorVVis = action.value; }
      else if (action.field === "codeEditorVbHorizontalScrollBarVisibility") { assert(snap.codeEditorVbHorizontalScrollBarVisibility === action.value, "scroll-vb-h", String(snap.codeEditorVbHorizontalScrollBarVisibility)); w.state.curCodeEditorVbHVis = action.value; }
      else if (action.field === "codeEditorVbVerticalScrollBarVisibility") { assert(snap.codeEditorVbVerticalScrollBarVisibility === action.value, "scroll-vb-v", String(snap.codeEditorVbVerticalScrollBarVisibility)); w.state.curCodeEditorVbVVis = action.value; }
      else if (action.field === "textViewerHorizontalScrollBarVisibility") { assert(snap.textViewerHorizontalScrollBarVisibility === action.value, "scroll-text-h", String(snap.textViewerHorizontalScrollBarVisibility)); w.state.curTextViewerHVis = action.value; }
      else if (action.field === "textViewerVerticalScrollBarVisibility") { assert(snap.textViewerVerticalScrollBarVisibility === action.value, "scroll-text-v", String(snap.textViewerVerticalScrollBarVisibility)); w.state.curTextViewerVVis = action.value; }
      else if (action.field === "outputHorizontalScrollBar") { assert(snap.outputHorizontalScrollBar === action.value, "scroll-output-h", String(snap.outputHorizontalScrollBar)); w.state.curOutputHScroll = action.value; }
      else if (action.field === "replVerticalScrollBar") { assert(snap.replVerticalScrollBar === action.value, "scroll-repl-v", String(snap.replVerticalScrollBar)); w.state.curReplVScroll = action.value; }
      else if (action.field === "outputTabSize") assert(snap.outputTabSize === action.value, "output-tab-size", String(snap.outputTabSize));
      else if (action.field === "outputZoom") assert(snap.outputZoom === action.value, "output-zoom", String(snap.outputZoom));
      else if (action.field === "replVbZoom") assert(snap.replVbZoom === action.value, "repl-vb-zoom", String(snap.replVbZoom));
      else if (action.field === "disassemblerShowCode") assert(snap.disassemblerShowCode === action.value, "disassembler-show-code", String(snap.disassemblerShowCode));
      else if (action.field === "disassemblerOpenNewTab") assert(snap.disassemblerOpenNewTab === action.value, "disassembler-open-tab", String(snap.disassemblerOpenNewTab));
      else if (action.field === "disassemblerMasmUppercaseMnemonics") assert(snap.disassemblerMasmUppercaseMnemonics === action.value, "disassembler-masm-upper", String(snap.disassemblerMasmUppercaseMnemonics));
    } else if (action.op === "themeReset") {
      assert(snap.highContrastExists === true, "high-contrast-exists", JSON.stringify(snap));
      assert(snap.kind === "Dark" && snap.showAllThemes === false, "theme-reset-dark", JSON.stringify(snap));
      assert((snap.systemHighContrast ?? null) === null, "theme-reset-system-hc-cleared", JSON.stringify(snap));
      assert(!snap.visibleThemes?.includes("HighContrast"), "hc-hidden-by-default", JSON.stringify(snap.visibleThemes));
      w.state.appliedHighContrast = false;
      w.state.curSystemHighContrast = null;
      w.state.curConfiguredTheme = snap.configuredThemeId ?? "Dark";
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
      }
      w.state.appliedHighContrast = snap.kind === "HighContrast";
      w.state.curConfiguredTheme = snap.configuredThemeId ?? w.state.curConfiguredTheme;
    } else if (action.op === "applyConfigured") {
      assert(snap.showAllThemes === action.showAll, "configured-show-all", String(snap.showAllThemes));
      if (w.state.curSystemHighContrast === true) {
        assert(snap.kind === "HighContrast" && snap.isHighContrast === true, "configured-os-hc-wins", JSON.stringify(snap));
      } else {
        assert(snap.kind === action.theme, "configured-theme-applied", action.theme + " -> " + JSON.stringify(snap));
      }
      w.state.appliedHighContrast = snap.kind === "HighContrast";
      w.state.curConfiguredTheme = snap.configuredThemeId ?? action.theme;
    } else if (action.op === "setSystemHighContrast") {
      assert((snap.systemHighContrast ?? null) === action.value, "system-hc-snapshot", String(snap.systemHighContrast));
      if (action.value === true) {
        assert(snap.kind === "HighContrast" && snap.osHighContrast === true, "system-hc-applied", JSON.stringify(snap));
        assert(snap.configuredThemeId !== "HighContrast", "system-hc-preserves-preference", JSON.stringify(snap));
      } else if (action.value === false) {
        assert(snap.osHighContrast === false, "system-hc-flag-cleared", JSON.stringify(snap));
        if (w.state.curSystemHighContrast === true)
          assert(snap.kind !== "HighContrast", "system-hc-restored-non-hc", JSON.stringify(snap));
      }
      w.state.curSystemHighContrast = action.value;
      w.state.appliedHighContrast = snap.kind === "HighContrast";
      w.state.curConfiguredTheme = snap.configuredThemeId ?? w.state.curConfiguredTheme;
    } else if (action.op === "cultureApply") {
      assert(snap.ok === true, "culture-ok");
      assert(Array.isArray(snap.availableCodes) && snap.availableCodes.includes("") &&
        snap.availableCodes.filter(c => c === "en").length === 1, "culture-available-english", JSON.stringify(snap.availableCodes));
      assert(!!snap.resolvedCode && snap.resolvedCode.length > 0, "culture-resolved-nonempty", String(snap.resolvedCode));
      assert(!!snap.menuEdit && snap.menuEdit !== "Menu_Edit", "culture-menu-localized", String(snap.menuEdit));
      if (action.code === "en") {
        assert(snap.currentCode === "en" && snap.resolvedCode === "en", "culture-en-resolved", JSON.stringify(snap));
        assert(snap.menuEdit === "_Edit", "culture-en-menu", String(snap.menuEdit));
      } else if (action.code === "de") {
        assert(snap.currentCode === "de" && snap.resolvedCode === "de", "culture-de-resolved", JSON.stringify(snap));
        assert(snap.menuEdit === "_Bearbeiten", "culture-de-menu", String(snap.menuEdit));
      } else if (action.code === "") {
        assert(snap.currentCode === "", "culture-system-current", String(snap.currentCode));
        if (action.systemCulture === "de-DE") {
          assert(snap.resolvedCode === "de", "culture-os-de-resolved", JSON.stringify(snap));
          assert(snap.menuEdit === "_Bearbeiten", "culture-os-de-menu", String(snap.menuEdit));
          assert(snap.cultureName === "de-DE", "culture-os-de-name", String(snap.cultureName));
        } else if (action.systemCulture === "en-US") {
          assert(snap.resolvedCode === "en", "culture-os-en-resolved", JSON.stringify(snap));
          assert(snap.menuEdit === "_Edit", "culture-os-en-menu", String(snap.menuEdit));
        }
      }
    } else if (action.op === "configureBg") {
      const active = w.state.curEnabled && w.state.curImages > 0;
      assert(active ? !!snap.targets?.CodeEditor : !snap.targets?.CodeEditor, "bg-codeeditor-active", JSON.stringify(snap.targets));
      const hexActive = w.state.curHexEnabled && w.state.curHexImages > 0;
      assert(snap.hexEditorMainEnabled === (hexActive && w.state.curApplyHexMain), "bg-hex-main-gate", `hex=${hexActive} gate=${w.state.curApplyHexMain} snap=${snap.hexEditorMainEnabled}`);
      assert(snap.hexEditorMemoryEnabled === (hexActive && w.state.curApplyHexMemory), "bg-hex-memory-gate", `hex=${hexActive} gate=${w.state.curApplyHexMemory} snap=${snap.hexEditorMemoryEnabled}`);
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
      const hp = profile(snap, "Hex Editor");
      w.state.savedHexImages = hp.images.length;
      w.state.savedHexEnabled = hp.enabled;
      w.state.savedApplyHexMain = snap.backgroundApplyHex ?? false;
      w.state.savedApplyHexMemory = snap.backgroundApplyHexViewer ?? true;
      assert(snap.codeEditorHorizontalScrollBarVisibility === w.state.curCodeEditorHVis, "save-scroll-code-h", String(snap.codeEditorHorizontalScrollBarVisibility));
      assert(snap.codeEditorVerticalScrollBarVisibility === w.state.curCodeEditorVVis, "save-scroll-code-v", String(snap.codeEditorVerticalScrollBarVisibility));
      assert(snap.codeEditorVbHorizontalScrollBarVisibility === w.state.curCodeEditorVbHVis, "save-scroll-vb-h", String(snap.codeEditorVbHorizontalScrollBarVisibility));
      assert(snap.codeEditorVbVerticalScrollBarVisibility === w.state.curCodeEditorVbVVis, "save-scroll-vb-v", String(snap.codeEditorVbVerticalScrollBarVisibility));
      assert(snap.textViewerHorizontalScrollBarVisibility === w.state.curTextViewerHVis, "save-scroll-text-h", String(snap.textViewerHorizontalScrollBarVisibility));
      assert(snap.textViewerVerticalScrollBarVisibility === w.state.curTextViewerVVis, "save-scroll-text-v", String(snap.textViewerVerticalScrollBarVisibility));
      assert(snap.outputHorizontalScrollBar === w.state.curOutputHScroll, "save-scroll-output-h", String(snap.outputHorizontalScrollBar));
      assert(snap.replVerticalScrollBar === w.state.curReplVScroll, "save-scroll-repl-v", String(snap.replVerticalScrollBar));
      w.state.savedCodeEditorHVis = snap.codeEditorHorizontalScrollBarVisibility ?? 0;
      w.state.savedCodeEditorVVis = snap.codeEditorVerticalScrollBarVisibility ?? 0;
      w.state.savedCodeEditorVbHVis = snap.codeEditorVbHorizontalScrollBarVisibility ?? 0;
      w.state.savedCodeEditorVbVVis = snap.codeEditorVbVerticalScrollBarVisibility ?? 0;
      w.state.savedTextViewerHVis = snap.textViewerHorizontalScrollBarVisibility ?? 0;
      w.state.savedTextViewerVVis = snap.textViewerVerticalScrollBarVisibility ?? 0;
      w.state.savedOutputHScroll = snap.outputHorizontalScrollBar ?? true;
      w.state.savedReplVScroll = snap.replVerticalScrollBar ?? true;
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
      const hp = profile(snap, "Hex Editor");
      assert(hp.images.length === w.state.savedHexImages, "reload-hex-images", JSON.stringify(hp.images));
      assert(hp.enabled === w.state.savedHexEnabled, "reload-hex-enabled", String(hp.enabled));
      assert(snap.backgroundApplyHex === w.state.savedApplyHexMain, "reload-apply-hex", String(snap.backgroundApplyHex));
      assert(snap.backgroundApplyHexViewer === w.state.savedApplyHexMemory, "reload-apply-hex-viewer", String(snap.backgroundApplyHexViewer));
      w.state.curHexImages = hp.images.length;
      w.state.curHexEnabled = hp.enabled;
      w.state.curApplyHexMain = snap.backgroundApplyHex ?? false;
      w.state.curApplyHexMemory = snap.backgroundApplyHexViewer ?? true;
      assert(snap.codeEditorHorizontalScrollBarVisibility === w.state.savedCodeEditorHVis, "reload-scroll-code-h", String(snap.codeEditorHorizontalScrollBarVisibility));
      assert(snap.codeEditorVerticalScrollBarVisibility === w.state.savedCodeEditorVVis, "reload-scroll-code-v", String(snap.codeEditorVerticalScrollBarVisibility));
      assert(snap.codeEditorVbHorizontalScrollBarVisibility === w.state.savedCodeEditorVbHVis, "reload-scroll-vb-h", String(snap.codeEditorVbHorizontalScrollBarVisibility));
      assert(snap.codeEditorVbVerticalScrollBarVisibility === w.state.savedCodeEditorVbVVis, "reload-scroll-vb-v", String(snap.codeEditorVbVerticalScrollBarVisibility));
      assert(snap.textViewerHorizontalScrollBarVisibility === w.state.savedTextViewerHVis, "reload-scroll-text-h", String(snap.textViewerHorizontalScrollBarVisibility));
      assert(snap.textViewerVerticalScrollBarVisibility === w.state.savedTextViewerVVis, "reload-scroll-text-v", String(snap.textViewerVerticalScrollBarVisibility));
      assert(snap.outputHorizontalScrollBar === w.state.savedOutputHScroll, "reload-scroll-output-h", String(snap.outputHorizontalScrollBar));
      assert(snap.replVerticalScrollBar === w.state.savedReplVScroll, "reload-scroll-repl-v", String(snap.replVerticalScrollBar));
      w.state.curCodeEditorHVis = snap.codeEditorHorizontalScrollBarVisibility ?? 0;
      w.state.curCodeEditorVVis = snap.codeEditorVerticalScrollBarVisibility ?? 0;
      w.state.curCodeEditorVbHVis = snap.codeEditorVbHorizontalScrollBarVisibility ?? 0;
      w.state.curCodeEditorVbVVis = snap.codeEditorVbVerticalScrollBarVisibility ?? 0;
      w.state.curTextViewerHVis = snap.textViewerHorizontalScrollBarVisibility ?? 0;
      w.state.curTextViewerVVis = snap.textViewerVerticalScrollBarVisibility ?? 0;
      w.state.curOutputHScroll = snap.outputHorizontalScrollBar ?? true;
      w.state.curReplVScroll = snap.replVerticalScrollBar ?? true;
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
