import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: DebuggerWindowViewModel multi-process attach metadata, per-file Debug
// Program options cache persistence, module breakpoint rows and Reload All Method Bodies wiring,
// driven through tests/DnSpy.App.TearHost (DebuggerTearHost.cs).
type Act =
  | { op: "launch" }
  | { op: "attachRequest"; pid: number; engine: string; address: string; port: number; suspended: boolean; mono: string }
  | { op: "storeProgramOptions"; path: string; engine: string; address: string; port: number; suspended: boolean; mono: string }
  | { op: "addModuleBreakpoint"; name: string; process: string; domain: string }
  | { op: "editModuleBreakpoint"; index: number; process: string; domain: string }
  | { op: "toggleModules"; value: boolean }
  | { op: "reloadAllMethodBodies"; module: string | null };

type ModuleBreakpoint = { name: string; process: string; domain: string; enabled: boolean };
type Snap = {
  ok: boolean;
  processCount: number;
  processes: string[];
  activeProcess: string | null;
  stopped: boolean;
  cacheAddress?: string | null;
  cachePort?: number | null;
  cacheSuspended?: boolean;
  cacheMono?: string | null;
  cacheEngine?: string | null;
  moduleCount: number;
  moduleNames: string[];
  moduleBreakpoints: ModuleBreakpoint[];
  modulesPane: boolean;
  modulesVmPresent: boolean;
  lastAttachPid?: number | null;
  lastAttachEngine?: string | null;
  lastAttachAddress?: string | null;
  lastAttachPort?: number | null;
  lastAttachSuspended?: boolean;
  lastAttachMono?: string | null;
  reloadAllCalls: (string | null)[];
  canReloadAll: boolean;
};

const dbg = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "dbgReset" });
    if (!reply.ok) throw new Error("debugger reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    const hostOp = "dbg" + action.op.charAt(0).toUpperCase() + action.op.slice(1);
    const reply = await app.harness.request({ ...action, op: hostOp }) as Snap;
    if (!reply.ok) throw new Error("debugger action failed: " + JSON.stringify(reply));
    return reply;
  },
  observe: async (app) => (await app.harness.request({ op: "dbgSnapshot" })) as Snap,
});

type State = { before: Snap | null };
const attach = { pid: 4321, engine: "Unity Connect", address: "127.0.0.1", port: 56234, suspended: true, mono: "/usr/bin/mono" };
const options = { path: "/tear/MyGame.exe", engine: "Unity Connect", address: "127.0.0.1", port: 55555, suspended: true, mono: "/opt/mono/bin/mono" };

export default test<Act, State, { dbg: typeof dbg }>({
  id: "debugger-engine-config-attach-module-reload",
  maxSteps: 9,
  hosts: { dbg },
  state: () => ({ before: null }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "launch" }, 4),
      choice<Act>({ op: "attachRequest", ...attach }, 3),
      choice<Act>({ op: "storeProgramOptions", path: options.path, engine: options.engine, address: options.address, port: options.port, suspended: options.suspended, mono: options.mono }, 2),
      choice<Act>({ op: "addModuleBreakpoint", name: "Unity*.dll", process: "Game", domain: "Default" }, 2),
      choice<Act>({ op: "editModuleBreakpoint", index: 0, process: "Player", domain: "Main" }, 2),
      choice<Act>({ op: "toggleModules", value: true }, 1),
      choice<Act>({ op: "toggleModules", value: false }, 1),
      choice<Act>({ op: "reloadAllMethodBodies", module: "Game.dll" }, 2),
      choice<Act>({ op: "reloadAllMethodBodies", module: null }, 1),
    ];
  },
  act(w, action) {
    w.state.before = w.snapshots.dbg ?? null;
    w.hosts.dbg.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const before = w.state.before;
    if (action.op === "launch" || action.op === "attachRequest") {
      assert(snap.processCount > 0, "process-created", "expected at least one process after " + action.op);
    }
    if (snap.processCount > 0) {
      assert(snap.activeProcess !== null && snap.processes.includes(snap.activeProcess), "active-process-in-list", JSON.stringify(snap));
    }
    if (action.op === "attachRequest") {
      assert(snap.lastAttachPid === action.pid && snap.lastAttachEngine === action.engine, "attach-metadata-engine", JSON.stringify(snap));
      assert(snap.lastAttachAddress === action.address && snap.lastAttachPort === action.port, "attach-metadata-agent", JSON.stringify(snap));
      assert(snap.lastAttachSuspended === action.suspended && snap.lastAttachMono === action.mono, "attach-metadata-flags", JSON.stringify(snap));
    }
    if (action.op === "storeProgramOptions") {
      assert(snap.cacheAddress === action.address && snap.cachePort === action.port, "options-cache-agent-roundtrip", JSON.stringify(snap));
      assert(snap.cacheSuspended === action.suspended && snap.cacheMono === action.mono && snap.cacheEngine === action.engine, "options-cache-flags-roundtrip", JSON.stringify(snap));
    }
    if (action.op === "addModuleBreakpoint") {
      assert(snap.moduleBreakpoints.some((b) => b.name === action.name && b.process === action.process && b.domain === action.domain), "module-breakpoint-added", JSON.stringify(snap.moduleBreakpoints));
    }
    if (action.op === "editModuleBreakpoint" && before !== null && before.moduleBreakpoints.length > 0) {
      const row = snap.moduleBreakpoints[Math.min(action.index, snap.moduleBreakpoints.length - 1)];
      assert(row.process === action.process && row.domain === action.domain, "module-breakpoint-edited", JSON.stringify(row));
    }
    if (action.op === "toggleModules") {
      assert(snap.modulesPane === action.value, "modules-pane-toggled", "expected=" + action.value + " actual=" + snap.modulesPane);
    }
    if (action.op === "reloadAllMethodBodies" && before !== null && before.canReloadAll) {
      assert(snap.reloadAllCalls.length === before.reloadAllCalls.length + 1, "reload-all-called", JSON.stringify(snap.reloadAllCalls));
      assert(snap.reloadAllCalls[snap.reloadAllCalls.length - 1] === action.module, "reload-all-module-arg", JSON.stringify(snap.reloadAllCalls));
    }
  },
  check(w) {
    const snap = w.snapshots.dbg;
    if (snap.processCount > 0) {
      assert(snap.activeProcess !== null && snap.processes.includes(snap.activeProcess), "active-process-stable", JSON.stringify(snap));
    }
    assert(snap.moduleBreakpoints.every((b) => typeof b.name === "string"), "module-breakpoint-shape", JSON.stringify(snap.moduleBreakpoints));
    w.collect(snap.processCount > 1 ? "multi-process" : snap.processCount === 1 ? "session" : "idle");
  },
});
