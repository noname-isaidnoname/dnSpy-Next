import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: real old classic Example1/Example2 .x.dll assemblies (built from the
// read-only old dnSpy tree, copied to a temp dir by TearHost) driven through the real
// SettingsDialog and MainWindow (tests/DnSpy.App.TearHost LegacyRealTearSupport ops).
type Act =
  | { op: "settingsOpen" }
  | { op: "settingsToggle" }
  | { op: "settingsSave" }
  | { op: "windowOpen" }
  | { op: "openExample2" }
  | { op: "openTreeChild" }
  | { op: "showToolWindow" }
  | { op: "closeToolWindow" }
  | { op: "shutdown" };

type Snap = {
  ok: boolean;
  titles?: string[];
  checkboxCount?: number;
  option1?: boolean;
  option2?: boolean;
  settingsJsonExists?: boolean;
  savedBool2?: boolean;
  failed?: number;
  toolWindows?: unknown[];
  extensions?: number;
  activeTitle?: string;
  activeHasSecret?: boolean;
  activeHasTooltipRef?: boolean;
  toolWindowTextBoxes?: number;
  toolWindowCount?: number;
  visible?: boolean;
  shown?: boolean;
  opened?: boolean;
  closed?: boolean;
  saved?: boolean;
};

interface State {
  dialogOpened: boolean;
  option2Toggled: boolean;
  saved: boolean;
  windowOpened: boolean;
  openedExample2: boolean;
  openedTreeChild: boolean;
  toolWindowShown: boolean;
}

const legacy = host<{ harness: Harness; bug?: string }, Act, Snap, Snap>({
  async open(ctx) {
    const harness = getHarness();
    // Warm the real shell process before the first timed step: cold extension discovery plus
    // window/dialog realization can exceed the 10 s host-call budget while parallel Tear models
    // saturate the CPU.
    await harness.request({ op: "legacyRealPrime" });
    return { harness, bug: ctx.bug };
  },
  async act(app, action) {
    if (app.bug === "real-legacy-drops-option2" && action.op === "settingsToggle") {
      // Planted product bug: the classic page OnApply/two-way binding never persists Option #2.
      const reply = await app.harness.request({ op: "legacyRealSettingsSnapshot" });
      return reply as Snap;
    }
    const map: Record<Act["op"], string> = {
      settingsOpen: "legacyRealSettingsOpen",
      settingsToggle: "legacyRealSettingsToggleOption2",
      settingsSave: "legacyRealSettingsSave",
      windowOpen: "legacyRealExtensionWindowOpen",
      openExample2: "legacyRealExtensionOpenExample2",
      openTreeChild: "legacyRealExtensionOpenTreeChild",
      showToolWindow: "legacyRealExtensionShowToolWindow",
      closeToolWindow: "legacyRealExtensionCloseToolWindow",
      shutdown: "legacyRealExtensionWindowShutdown",
    };
    const reply = await app.harness.request({ op: map[action.op] });
    if (!reply.ok) throw new Error("legacy real op failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => {
    const snap = await app.harness.request({ op: "legacyRealExtensionOpenSnapshot" });
    return snap as Snap;
  },
});

export default test<Act, State, { legacy: typeof legacy }>({
  id: "legacy-real-old-extensions-ui-lifecycle",
  bug: "real-legacy-drops-option2",
  maxSteps: 6,
  hosts: { legacy },
  state: () => ({
    dialogOpened: false,
    option2Toggled: false,
    saved: false,
    windowOpened: false,
    openedExample2: false,
    openedTreeChild: false,
    toolWindowShown: false,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "settingsOpen" }, 1),
      choice<Act>({ op: "settingsToggle" }, 1),
      choice<Act>({ op: "settingsSave" }, 1),
      choice<Act>({ op: "windowOpen" }, 1),
      choice<Act>({ op: "openExample2" }, 1),
      choice<Act>({ op: "openTreeChild" }, 1),
      choice<Act>({ op: "showToolWindow" }, 1),
      choice<Act>({ op: "closeToolWindow" }, 1),
      choice<Act>({ op: "shutdown" }, 1),
    ];
  },
  act(w, action) {
    if (action.op === "settingsOpen") {
      w.state.option2Toggled = false;
      w.state.saved = false;
      w.state.windowOpened = false;
      w.state.toolWindowShown = false;
    } else if (action.op === "windowOpen") {
      w.state.dialogOpened = false;
      w.state.option2Toggled = false;
      w.state.saved = false;
      w.state.toolWindowShown = false;
    } else if (action.op === "settingsToggle" || action.op === "settingsSave") {
      w.state.windowOpened = false;
      w.state.toolWindowShown = false;
    } else if (action.op === "showToolWindow" || action.op === "closeToolWindow" || action.op === "openExample2" || action.op === "openTreeChild") {
      w.state.dialogOpened = false;
      w.state.option2Toggled = false;
      w.state.saved = false;
      if (action.op === "showToolWindow") w.state.windowOpened = true;
    }
    w.hosts.legacy.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "settingsOpen") {
      if ((snap.titles ?? []).includes("MySettings")) {
        assert((snap.checkboxCount ?? 0) === 2, "open-xaml-checkboxes", String(snap.checkboxCount));
        assert(snap.option1 === true, "open-default-option1-true", String(snap.option1));
        assert(snap.failed === 0, "open-no-failures", String(snap.failed));
      }
      w.state.dialogOpened = true;
    } else if (action.op === "settingsToggle") {
      assert(snap.option2 === true, "toggle-option2-true", String(snap.option2));
      w.state.option2Toggled = true;
    } else if (action.op === "settingsSave") {
      assert(snap.saved === true, "save-ok", String(snap.saved));
      assert(snap.settingsJsonExists === true, "save-legacy-settings-json", String(snap.settingsJsonExists));
      if (w.state.option2Toggled)
        assert(snap.savedBool2 === true, "save-option2-persisted", String(snap.savedBool2));
      w.state.saved = true;
    } else if (action.op === "windowOpen") {
      if ((snap.extensions ?? 0) > 0) {
        assert(snap.failed === 0, "window-no-failures", String(snap.failed));
        assert((snap.toolWindows ?? []).length >= 1, "window-example2-toolwindow", JSON.stringify(snap.toolWindows));
      }
      w.state.windowOpened = true;
    } else if (action.op === "openExample2") {
      assert(snap.activeHasSecret === true, "ex2-idecompileself-secret", String(snap.activeHasSecret));
      assert(snap.activeHasTooltipRef === true, "ex2-idecompileself-comment", String(snap.activeHasTooltipRef));
      w.state.openedExample2 = true;
      w.state.windowOpened = true;
    } else if (action.op === "openTreeChild") {
      assert((snap.activeTitle ?? "").length > 0, "tree-child-active-tab", String(snap.activeTitle));
      w.state.openedTreeChild = true;
    } else if (action.op === "showToolWindow") {
      assert(snap.opened === true, "show-toolwindow-opened", String(snap.opened));
      assert(snap.shown === true, "show-toolwindow-shown", String(snap.shown));
      assert(snap.visible === true, "show-toolwindow-visible", JSON.stringify(snap));
      if ((snap.toolWindowTextBoxes ?? 0) > 0)
        assert(snap.toolWindowTextBoxes === 4, "show-toolwindow-xaml-textboxes", String(snap.toolWindowTextBoxes));
      w.state.toolWindowShown = true;
    } else if (action.op === "closeToolWindow") {
      assert(snap.closed === true, "close-toolwindow-closed", String(snap.closed));
      assert(snap.shown === false, "close-toolwindow-hidden", String(snap.shown));
      assert(snap.visible === false, "close-toolwindow-not-visible", String(snap.visible));
      w.state.toolWindowShown = false;
    }
  },
  check(w) {
    const snap = w.snapshots.legacy as Snap | undefined;
    if (w.state.dialogOpened && (snap?.titles ?? []).includes("MySettings"))
      assert((snap?.checkboxCount ?? 0) === 2, "check-xaml-checkboxes", String(snap?.checkboxCount));
    if (w.state.saved && snap?.savedBool2 !== undefined)
      assert(snap.savedBool2 === true, "check-option2-persisted", String(snap.savedBool2));
    if (w.state.windowOpened)
      assert((snap?.failed ?? 0) === 0, "check-no-failures", String(snap?.failed));
  },
});
