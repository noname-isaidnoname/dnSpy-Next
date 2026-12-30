import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: legacy dnSpy.xml migration (SettingsService/LegacySettingsImporter)
// and classic .x.dll extension discovery/lifecycle (ExtensionHost/LegacyExtensionHost),
// driven through tests/DnSpy.App.TearHost (LegacyTearSupport operations).
type Act =
  | { op: "migrationReset" }
  | { op: "migrationModifyOld" }
  | { op: "extensionReset" }
  | { op: "extensionCommand" }
  | { op: "extensionAppLoaded" }
  | { op: "extensionSaveSettings" }
  | { op: "extensionShutdown" }
  | { op: "extensionRediscover" };

type Snap = {
  ok: boolean;
  theme?: string;
  language?: string;
  explorerSyntaxHighlight?: boolean;
  bookmarkCount?: number;
  breakpointCount?: number;
  watchCount?: number;
  toolWindowIds?: string[];
  savedTabCount?: number;
  savedTabPath?: string;
  savedTabZoom?: number;
  savedTabCaretOffset?: number;
  imported?: boolean;
  jsonExists?: boolean;
  legacyExtensions?: number;
  features?: number;
  commands?: number;
  menuItems?: number;
  toolWindows?: number;
  settingsPages?: number;
  decompilers?: number;
  output?: number;
  failed?: number;
  events?: string[];
  settingsJsonExists?: boolean;
  settingsHasApplied?: boolean;
  settingsHasRan?: boolean;
};

interface State {
  migrationResetDone: boolean;
  extensionResetDone: boolean;
  extensionCommandCount: number;
  extensionMenuCount: number;
  extensionFeatureCount: number;
}

const legacy = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    return { harness: getHarness() };
  },
  async act(app, action) {
    const map: Record<string, string> = {
      migrationReset: "legacyMigrationReset",
      migrationModifyOld: "legacyMigrationModifyOld",
      extensionReset: "legacyExtensionReset",
      extensionCommand: "legacyExtensionCommand",
      extensionAppLoaded: "legacyExtensionAppLoaded",
      extensionSaveSettings: "legacyExtensionSaveSettings",
      extensionShutdown: "legacyExtensionShutdown",
      extensionRediscover: "legacyExtensionRediscover",
    };
    const reply = await app.harness.request({ op: map[action.op] ?? action.op });
    if (!reply.ok) throw new Error("legacy op failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "legacySnapshot" })) as Snap,
});

function rememberExtensionCounts(w: any, snap: Snap) {
  w.state.extensionResetDone = true;
  w.state.extensionCommandCount = snap.commands ?? 0;
  w.state.extensionMenuCount = snap.menuItems ?? 0;
  w.state.extensionFeatureCount = snap.features ?? 0;
}

export default test<Act, State, { legacy: typeof legacy }>({
  id: "legacy-settings-migration-and-extension-lifecycle",
  maxSteps: 12,
  hosts: { legacy },
  state: () => ({
    migrationResetDone: false,
    extensionResetDone: false,
    extensionCommandCount: 0,
    extensionMenuCount: 0,
    extensionFeatureCount: 0,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "migrationReset" }, 2),
      choice<Act>({ op: "migrationModifyOld" }, 1),
      choice<Act>({ op: "extensionReset" }, 2),
      choice<Act>({ op: "extensionCommand" }, 2),
      choice<Act>({ op: "extensionAppLoaded" }, 2),
      choice<Act>({ op: "extensionSaveSettings" }, 2),
      choice<Act>({ op: "extensionShutdown" }, 1),
      choice<Act>({ op: "extensionRediscover" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.legacy.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "migrationReset") {
      assert(snap.imported === true, "migration-imported", JSON.stringify(snap));
      assert(snap.theme === "Blue", "migration-theme-blue", String(snap.theme));
      assert(snap.language === "IL", "migration-language-il", String(snap.language));
      assert(snap.explorerSyntaxHighlight === false, "migration-explorer-setting", String(snap.explorerSyntaxHighlight));
      assert(snap.bookmarkCount === 1, "migration-bookmark", String(snap.bookmarkCount));
      assert(snap.breakpointCount === 1, "migration-breakpoint", String(snap.breakpointCount));
      assert(snap.watchCount === 2, "migration-watch", String(snap.watchCount));
      assert((snap.toolWindowIds ?? []).includes("Bookmarks"), "migration-layout", JSON.stringify(snap.toolWindowIds));
      assert(snap.savedTabCount === 1, "migration-saved-tab-count", String(snap.savedTabCount));
      assert((snap.savedTabPath ?? "").toUpperCase().endsWith("DNSPY.SAMPLELIBRARY.DLL"), "migration-saved-tab-path", String(snap.savedTabPath));
      assert(snap.savedTabZoom === 150, "migration-saved-tab-zoom", String(snap.savedTabZoom));
      assert(snap.savedTabCaretOffset === 12, "migration-saved-tab-caret", String(snap.savedTabCaretOffset));
      assert(snap.jsonExists === true, "migration-json-persisted");
      w.state.migrationResetDone = true;
    } else if (action.op === "migrationModifyOld") {
      assert(snap.imported === false, "migration-no-reimport", JSON.stringify(snap));
      assert(snap.theme === "Blue", "migration-keeps-saved-profile", String(snap.theme));
      w.state.migrationResetDone = true;
    } else if (action.op === "extensionReset") {
      assert(snap.failed === 0, "extension-no-failures", JSON.stringify(snap));
      assert(snap.legacyExtensions === 1, "extension-loaded", String(snap.legacyExtensions));
      assert((snap.commands ?? 0) > 0 && (snap.menuItems ?? 0) > 0, "extension-contributions", JSON.stringify(snap));
      assert((snap.toolWindows ?? 0) >= 1, "extension-toolwindow", String(snap.toolWindows));
      assert((snap.settingsPages ?? 0) >= 1, "extension-settings-page", String(snap.settingsPages));
      assert((snap.events ?? []).includes("Event:Loaded"), "extension-lifecycle-loaded", JSON.stringify(snap.events));
      assert((snap.events ?? []).includes("Auto:Before"), "extension-autoload-before", JSON.stringify(snap.events));
      rememberExtensionCounts(w, snap);
    } else if (action.op === "extensionCommand") {
      assert((snap.events ?? []).includes("Event:Loaded"), "extension-loaded-before-command", JSON.stringify(snap.events));
      assert((snap.events ?? []).includes("Command:Executed"), "extension-command-executed", JSON.stringify(snap.events));
      assert((snap.output ?? 0) > 0, "extension-command-output", String(snap.output));
      rememberExtensionCounts(w, snap);
    } else if (action.op === "extensionAppLoaded") {
      assert((snap.events ?? []).includes("Event:AppLoaded"), "extension-apploaded-event", JSON.stringify(snap.events));
      rememberExtensionCounts(w, snap);
    } else if (action.op === "extensionSaveSettings") {
      assert(snap.settingsJsonExists === true, "extension-settings-json");
      assert(snap.settingsHasApplied === true, "extension-settings-applied");
      rememberExtensionCounts(w, snap);
    } else if (action.op === "extensionShutdown") {
      assert((snap.events ?? []).includes("Event:AppExit"), "extension-appexit-event", JSON.stringify(snap.events));
      rememberExtensionCounts(w, snap);
    } else if (action.op === "extensionRediscover") {
      assert(snap.legacyExtensions === 1, "extension-rediscovered", String(snap.legacyExtensions));
      assert(snap.failed === 0, "extension-rediscover-no-failures", JSON.stringify(snap));
      if (w.state.extensionCommandCount > 0)
        assert(snap.commands === w.state.extensionCommandCount, "extension-no-duplicate-commands", String(snap.commands) + " vs " + w.state.extensionCommandCount);
      if (w.state.extensionMenuCount > 0)
        assert(snap.menuItems === w.state.extensionMenuCount, "extension-no-duplicate-menus", String(snap.menuItems) + " vs " + w.state.extensionMenuCount);
      if (w.state.extensionFeatureCount > 0)
        assert(snap.features === w.state.extensionFeatureCount, "extension-no-duplicate-features", String(snap.features) + " vs " + w.state.extensionFeatureCount);
      rememberExtensionCounts(w, snap);
    }
  },
  check(w) {
    const snap = w.snapshots.legacy;
    assert((snap.failed ?? 0) === 0, "no-extension-failures", String(snap.failed));
    if (w.state.migrationResetDone)
      assert(snap.theme === "Blue", "theme-preserved", String(snap.theme));
    if (w.state.extensionResetDone)
      assert((snap.legacyExtensions ?? 0) >= 1, "legacy-extension-present", String(snap.legacyExtensions));
  },
});
