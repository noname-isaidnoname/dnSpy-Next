import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: DebuggerWindowViewModel multiple memory windows, editable memory write-back,
// per-process memory snapshots and breakpoint list/XML operations, driven through
// tests/DnSpy.App.TearHost (DebuggerTearHost.cs).
type Act =
  | { op: "launch" }
  | { op: "readMemory"; address: number; count: number }
  | { op: "showMemory"; index: number; address: number; count: number }
  | { op: "selectMemory"; index: number }
  | { op: "editMemory"; offset: number; value: number }
  | { op: "addBreakpoint"; file: string; line: number }
  | { op: "setSearch"; text: string }
  | { op: "toggleMatching" }
  | { op: "removeMatching" }
  | { op: "selectBreakpoint"; file: string; line: number }
  | { op: "exportSelected" }
  | { op: "reimportSelected" }
  | { op: "selectProcess"; index: number };
type Breakpoint = { file: string; line: number; enabled: boolean; verified: boolean };
type Snap = {
  ok: boolean;
  processCount: number;
  processes: string[];
  activeProcess: string | null;
  stopped: boolean;
  memoryIndex: number;
  memoryBytes: string;
  memoryStatus: string;
  memoryLocalOnly: boolean;
  memoryCount: number;
  writeCount: number;
  breakpointCount: number;
  breakpoints: Breakpoint[];
  search: string;
  exported: string;
  visibleBreakpointCount: number;
  visibleBreakpointLines: number[];
  selectedLines: number[];
  changed?: boolean;
  writesBefore?: number;
  importedCount?: number;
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

export default test<Act, State, { dbg: typeof dbg }>({
  id: "debugger-session-memory-breakpoints",
  maxSteps: 10,
  hosts: { dbg },
  state: () => ({ before: null }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "launch" }, 3),
      choice<Act>({ op: "readMemory", address: 0x1000, count: 16 }, 2),
      choice<Act>({ op: "showMemory", index: 1, address: 0x2000, count: 8 }, 2),
      choice<Act>({ op: "showMemory", index: 2, address: 0x3000, count: 4 }, 1),
      choice<Act>({ op: "selectMemory", index: 0 }, 2),
      choice<Act>({ op: "selectMemory", index: 1 }, 2),
      choice<Act>({ op: "selectMemory", index: 2 }, 1),
      choice<Act>({ op: "editMemory", offset: 0, value: 0xAB }, 2),
      choice<Act>({ op: "editMemory", offset: 1, value: 0xCD }, 2),
      choice<Act>({ op: "addBreakpoint", file: "/tear/Tear.cs", line: 10 }, 2),
      choice<Act>({ op: "addBreakpoint", file: "/tear/Tear.cs", line: 20 }, 2),
      choice<Act>({ op: "addBreakpoint", file: "/tear/Tear.cs", line: 30 }, 1),
      choice<Act>({ op: "setSearch", text: "Tear.cs:10" }, 2),
      choice<Act>({ op: "setSearch", text: "" }, 2),
      choice<Act>({ op: "selectBreakpoint", file: "/tear/Tear.cs", line: 10 }, 2),
      choice<Act>({ op: "exportSelected" }, 2),
      choice<Act>({ op: "reimportSelected" }, 1),
      choice<Act>({ op: "toggleMatching" }, 2),
      choice<Act>({ op: "removeMatching" }, 1),
      choice<Act>({ op: "selectProcess", index: 0 }, 1),
      choice<Act>({ op: "selectProcess", index: 1 }, 1),
    ];
  },
  act(w, action) {
    w.state.before = w.snapshots.dbg ?? null;
    w.hosts.dbg.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assert(snap.memoryCount === 4, "four-memory-windows", `Expected 4 memory windows, got ${snap.memoryCount}`);
    assert(snap.memoryIndex >= 0 && snap.memoryIndex < snap.memoryCount, "memory-index-in-range", `index ${snap.memoryIndex}`);
    assert(snap.breakpointCount === snap.breakpoints.length, "breakpoint-count-matches", `count=${snap.breakpointCount} rows=${snap.breakpoints.length}`);
    const keys = snap.breakpoints.map((b) => b.file + ":" + b.line);
    assert(new Set(keys).size === keys.length, "breakpoint-rows-unique", `duplicate breakpoint rows: ${keys.join(",")}`);
    if (snap.processCount > 0) {
      assert(snap.activeProcess !== null && snap.processes.includes(snap.activeProcess), "active-process-in-list", `active=${snap.activeProcess} list=${snap.processes.join(",")}`);
    }
    if (action.op === "selectMemory") {
      const expected = Math.max(0, Math.min(3, action.index));
      assert(snap.memoryIndex === expected, "select-memory-updates-index", `requested=${action.index} actual=${snap.memoryIndex} expected=${expected}`);
    }
    if (action.op === "addBreakpoint") {
      assert(
        snap.breakpoints.some((b) => b.file === action.file && b.line === action.line),
        "add-breakpoint-creates-row",
        `missing ${action.file}:${action.line} in ${JSON.stringify(snap.breakpoints)}`,
      );
    }
    const before = w.state.before;
    if (action.op === "toggleMatching" && before && before.visibleBreakpointCount > 0) {
      const changed = snap.breakpoints.some((b) => {
        const old = before.breakpoints.find((x) => x.file === b.file && x.line === b.line);
        return old !== undefined && old.enabled !== b.enabled;
      });
      assert(changed, "toggle-matching-flips-enabled", `no breakpoint enabled state changed; search=${before.search}`);
    }
    if (action.op === "removeMatching" && before && before.search !== "" && before.visibleBreakpointCount > 0) {
      assert(snap.visibleBreakpointCount === 0, "remove-matching-removes-visible", `visible=${snap.visibleBreakpointCount} search=${snap.search} beforeVisible=${before.visibleBreakpointCount}`);
    }
    if (action.op === "editMemory" && snap.changed) {
      const offset = action.offset;
      const bytes = snap.memoryBytes;
      const actual = bytes.length >= (offset + 1) * 2 ? parseInt(bytes.slice(offset * 2, offset * 2 + 2), 16) : -1;
      assert(actual === action.value, "memory-edit-writes-byte", `offset=${offset} expected=${action.value.toString(16)} actual=${actual.toString(16)} bytes=${bytes}`);
      assert(snap.writeCount > (snap.writesBefore ?? 0), "memory-edit-sends-write", `writeCount=${snap.writeCount} before=${snap.writesBefore}`);
    }
    if (action.op === "exportSelected" && snap.selectedLines.length > 0) {
      assert(snap.exported.includes("<" + "settings"), "exported-xml-has-settings-root", `exported=${snap.exported}`);
      assert(snap.exported.includes("Line="), "exported-xml-has-breakpoint-lines", `exported=${snap.exported}`);
    }
    if (snap.search === "") {
      assert(snap.visibleBreakpointCount === snap.breakpointCount, "empty-search-shows-all", `visible=${snap.visibleBreakpointCount} total=${snap.breakpointCount}`);
    }
    assert(snap.visibleBreakpointCount <= snap.breakpointCount, "visible-subset-of-all", `visible=${snap.visibleBreakpointCount} total=${snap.breakpointCount}`);
  },
  check(w) {
    const snap = w.snapshots.dbg;
    assert(snap.memoryCount === 4, "four-memory-windows-stable", `count=${snap.memoryCount}`);
    assert(snap.breakpointCount === snap.breakpoints.length, "breakpoint-count-stable", `count=${snap.breakpointCount} rows=${snap.breakpoints.length}`);
    if (snap.memoryLocalOnly) {
      assert(snap.memoryStatus.length > 0, "local-only-memory-has-status", `status=${snap.memoryStatus}`);
    }
    if (snap.processCount > 0) {
      assert(snap.activeProcess !== null && snap.processes.includes(snap.activeProcess), "active-process-stable", `active=${snap.activeProcess}`);
    }
    w.collect(snap.processCount > 1 ? "multi-process" : snap.processCount === 1 ? "session" : "idle");
  },
});
