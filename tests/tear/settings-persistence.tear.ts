import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: SettingsService / AppSettings persistence, normalization and validation
// from src/DnSpy.App/Services/SettingsService.cs, driven through tests/DnSpy.App.TearHost.
type Act =
  | { op: "setTheme"; value: string }
  | { op: "setFontSize"; value: number }
  | { op: "setTimestamp"; value: string }
  | { op: "setMaxRecentFiles"; value: number }
  | { op: "setLanguage"; value: string }
  | { op: "addNullEntries" }
  | { op: "normalize" }
  | { op: "save" }
  | { op: "reload" };
type Snap = {
  ok: boolean;
  theme: string;
  fontSize: number;
  outputTimestampFormat: string;
  maxRecentFiles: number;
  language: string;
  tabGroupCount: number;
  tabGroupOrientations: string[];
  toolWindowCount: number;
  toolWindowIds: string[];
  recentFiles: string[];
  lastLoadError?: string | null;
};
interface State {
  savedTheme: string;
  nullInjected: boolean;
}

const settings = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "settingsReset" });
    if (!reply.ok) throw new Error("settings reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "setTheme") reply = await app.harness.request({ op: "settingsSet", field: "theme", value: action.value });
    else if (action.op === "setFontSize") reply = await app.harness.request({ op: "settingsSet", field: "fontSize", value: action.value });
    else if (action.op === "setTimestamp") reply = await app.harness.request({ op: "settingsSet", field: "outputTimestampFormat", value: action.value });
    else if (action.op === "setMaxRecentFiles") reply = await app.harness.request({ op: "settingsSet", field: "maxRecentFiles", value: action.value });
    else if (action.op === "setLanguage") reply = await app.harness.request({ op: "settingsSet", field: "language", value: action.value });
    else if (action.op === "addNullEntries") reply = await app.harness.request({ op: "settingsAddNullEntries" });
    else if (action.op === "normalize") reply = await app.harness.request({ op: "settingsNormalize" });
    else if (action.op === "save") reply = await app.harness.request({ op: "settingsSave" });
    else reply = await app.harness.request({ op: "settingsReload" });
    if (!reply.ok) throw new Error("settings action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "settingsSnapshot" })) as Snap,
});

function assertNormalized(snap: Snap, label: string) {
  assert(snap.theme.length > 0, label + "-theme-nonempty", `theme=${JSON.stringify(snap.theme)}`);
  assert(Number.isFinite(snap.fontSize) && snap.fontSize >= 1 && snap.fontSize <= 200, label + "-font-range", `fontSize=${snap.fontSize}`);
  assert(snap.outputTimestampFormat.length > 0, label + "-timestamp-nonempty", `format=${JSON.stringify(snap.outputTimestampFormat)}`);
  assert(snap.maxRecentFiles >= 1 && snap.maxRecentFiles <= 30, label + "-max-recent-range", `maxRecentFiles=${snap.maxRecentFiles}`);
  assert(["CSharp", "IL", "VisualBasic", "Mixed"].includes(snap.language), label + "-language-known", `language=${snap.language}`);
}

export default test<Act, State, { settings: typeof settings }>({
  id: "settings-persistence-normalize",
  maxSteps: 10,
  hosts: { settings },
  state: () => ({ savedTheme: "Dark", nullInjected: false }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "setTheme", value: "Light" }, 2),
      choice<Act>({ op: "setTheme", value: "" }, 1),
      choice<Act>({ op: "setFontSize", value: 20 }, 2),
      choice<Act>({ op: "setFontSize", value: 999 }, 1),
      choice<Act>({ op: "setFontSize", value: 0 }, 1),
      choice<Act>({ op: "setTimestamp", value: "yyyy" }, 1),
      choice<Act>({ op: "setTimestamp", value: "" }, 2),
      choice<Act>({ op: "setMaxRecentFiles", value: 99 }, 1),
      choice<Act>({ op: "setMaxRecentFiles", value: 0 }, 1),
      choice<Act>({ op: "setLanguage", value: "vb" }, 1),
      choice<Act>({ op: "setLanguage", value: "bogus" }, 1),
      choice<Act>({ op: "addNullEntries" }, 2),
      choice<Act>({ op: "normalize" }, 2),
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
    if (action.op === "setTheme") {
      assert(snap.theme === action.value, "set-theme", `theme=${snap.theme}`);
    } else if (action.op === "setFontSize") {
      assert(snap.fontSize === action.value, "set-font-size", `fontSize=${snap.fontSize}`);
    } else if (action.op === "setTimestamp") {
      assert(snap.outputTimestampFormat === action.value, "set-timestamp", `format=${snap.outputTimestampFormat}`);
    } else if (action.op === "setMaxRecentFiles") {
      assert(snap.maxRecentFiles === action.value, "set-max-recent", `max=${snap.maxRecentFiles}`);
    } else if (action.op === "setLanguage") {
      assert(snap.language === action.value, "set-language", `language=${snap.language}`);
    } else if (action.op === "addNullEntries") {
      assert(snap.tabGroupCount === 2 && snap.toolWindowCount === 2, "inject-null-entries", `tabs=${snap.tabGroupCount} tools=${snap.toolWindowCount}`);
      w.state.nullInjected = true;
    } else if (action.op === "normalize") {
      assertNormalized(snap, "normalize");
      if (w.state.nullInjected)
        assert(snap.tabGroupCount === 1 && snap.toolWindowCount === 1, "normalize-drops-null-entries", `tabs=${snap.tabGroupCount} tools=${snap.toolWindowCount}`);
      else
        assert(snap.tabGroupCount <= 1 && snap.toolWindowCount <= 1, "normalize-keeps-valid-entries", `tabs=${snap.tabGroupCount} tools=${snap.toolWindowCount}`);
      w.state.nullInjected = false;
    } else if (action.op === "save") {
      assertNormalized(snap, "save");
      assert(snap.tabGroupCount <= 1 && snap.toolWindowCount <= 1, "save-drops-null-entries", `tabs=${snap.tabGroupCount} tools=${snap.toolWindowCount}`);
      w.state.nullInjected = false;
      w.state.savedTheme = snap.theme;
    } else if (action.op === "reload") {
      assertNormalized(snap, "reload");
      assert(snap.lastLoadError === null || snap.lastLoadError === undefined, "reload-no-error", `error=${snap.lastLoadError}`);
      assert(snap.theme === w.state.savedTheme, "reload-restores-saved-theme", `theme=${snap.theme} saved=${w.state.savedTheme}`);
      w.state.nullInjected = false;
    }
  },
  check(w) {
    const snap = w.snapshots.settings;
    assert(snap.tabGroupCount >= 0 && snap.toolWindowCount >= 0, "counts-nonnegative", `tabs=${snap.tabGroupCount} tools=${snap.toolWindowCount}`);
    w.collect(snap.theme.length > 0 ? "themed" : "unthemed");
  },
});
