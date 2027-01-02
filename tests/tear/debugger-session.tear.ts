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
  | { op: "selectProcess"; index: number }
  | { op: "updateSettings"; useHex?: boolean; digitSeparators?: boolean; syntaxHighlight?: boolean; hideDeprecatedError?: boolean; callStackShowModuleNames?: boolean; outputStdout?: boolean; stopAtEntryDefault?: boolean; runtime?: string; language?: string }
  | { op: "setEvaluatorLanguage"; language: string }
  | { op: "storeProgramOptions"; path?: string; engine?: string; address?: string; port?: number; suspended?: boolean; mono?: string }
  | { op: "disassemble"; address: number; count: number }
  | { op: "updateDisassembler"; syntax?: string; showAddress?: boolean; showBytes?: boolean; addLabels?: boolean; blankLines?: boolean; showILCode?: boolean }
  | { op: "showFrameDisassembly" }
  | { op: "toggleModules"; value: boolean }
  | { op: "addModule"; name: string; path?: string; address?: number; size?: number; process?: string; domain?: string }
  | { op: "addModuleBreakpoint"; name: string; process?: string; domain?: string }
  | { op: "editModuleBreakpoint"; index: number; name?: string; process?: string; domain?: string }
  | { op: "attachRequest"; pid: number; engine?: string; address?: string; port?: number; suspended?: boolean; mono?: string }
  | { op: "reloadAllMethodBodies"; module?: string }
  | { op: "makeObjectId"; name: string }
  | { op: "deleteObjectId" }
  | { op: "evaluate"; expression: string };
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
  useHex: boolean;
  digitSeparators: boolean;
  syntaxHighlight: boolean;
  hideDeprecatedError: boolean;
  callStackShowModuleNames: boolean;
  showProgramStdout: boolean;
  selectedLanguage: string;
  runtimeSelection: string;
  runtimeLanguages: Record<string, string>;
  stopAtEntry: boolean;
  variableTexts: string[];
  stackCount: number;
  stackTexts: string[];
  cacheAddress: string | null;
  cachePort: number | null;
  cacheSuspended: boolean;
  cacheMono: string | null;
  cacheEngine: string | null;
  disassemblyShowAddress: boolean;
  disassemblyShowBytes: boolean;
  disassemblerShowAddress: boolean;
  disassemblerShowBytes: boolean;
  disassemblerAddLabels: boolean;
  disassemblerBlankLines: boolean;
  disassemblerShowILCode: boolean;
  disassemblerSyntax: string;
  disassemblyStatus: string;
  disassemblyManagedIL: boolean;
  disassemblyCount: number;
  disassemblyRows: { kind: string; address: string; bytes: string; instruction: string; symbol: string; display: string }[];
  modulesPane: boolean;
  modulesVmPresent: boolean;
  moduleCount: number;
  moduleNames: string[];
  moduleBreakpoints: { name: string; process: string; domain: string; enabled: boolean }[];
  lastAttachPid: number | null;
  lastAttachEngine: string | null;
  lastAttachAddress: string | null;
  lastAttachPort: number | null;
  lastAttachSuspended: boolean | null;
  lastAttachMono: string | null;
  reloadAllCalls: (string | null)[];
  canReloadAll: boolean;
  objectIds: { id: number; name: string; display: string }[];
  objectIdCount: number;
  evaluateSuccess: boolean;
  evaluateResult: string;
  evaluateIsError: boolean;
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
  maxSteps: 16,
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
      choice<Act>({ op: "updateSettings", useHex: false, digitSeparators: true, syntaxHighlight: false, hideDeprecatedError: true, callStackShowModuleNames: false, outputStdout: false, stopAtEntryDefault: true, runtime: ".NET Framework", language: "Visual Basic" }, 2),
      choice<Act>({ op: "setEvaluatorLanguage", language: "C#" }, 2),
      choice<Act>({ op: "storeProgramOptions", path: "/tear/UnityPlayer.exe", engine: "Unity Connect", address: "10.0.0.2", port: 55555, suspended: true, mono: "/usr/bin/mono" }, 2),
      choice<Act>({ op: "disassemble", address: 0x1000, count: 2 }, 2),
      choice<Act>({ op: "updateDisassembler", syntax: "Gas", showAddress: false, showBytes: false, addLabels: false, blankLines: false, showILCode: false }, 2),
      choice<Act>({ op: "showFrameDisassembly" }, 1),
      choice<Act>({ op: "toggleModules", value: true }, 2),
      choice<Act>({ op: "addModule", name: "TearSample.dll", path: "/tear/TearSample.dll", address: 0x1000, size: 0x1000, process: "app", domain: "Default" }, 2),
      choice<Act>({ op: "addModuleBreakpoint", name: "*.dll", process: "app", domain: "Default" }, 2),
      choice<Act>({ op: "editModuleBreakpoint", index: 0, name: "TearSample.dll", process: "tear-app", domain: "TearDomain" }, 2),
      choice<Act>({ op: "attachRequest", pid: 4321, engine: "Unity Connect", address: "127.0.0.1", port: 55555, suspended: true, mono: "/usr/bin/mono" }, 1),
      choice<Act>({ op: "reloadAllMethodBodies", module: "/tear/TearSample.dll" }, 1),
      choice<Act>({ op: "makeObjectId", name: "obj" }, 2),
      choice<Act>({ op: "evaluate", expression: "$1" }, 2),
      choice<Act>({ op: "deleteObjectId" }, 1),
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
    if (action.op === "updateSettings") {
      if (action.useHex !== undefined) assert(snap.useHex === action.useHex, "live-use-hex", `expected ${action.useHex} got ${snap.useHex}`);
      if (action.digitSeparators !== undefined) assert(snap.digitSeparators === action.digitSeparators, "live-digit-separators", `expected ${action.digitSeparators} got ${snap.digitSeparators}`);
      if (action.syntaxHighlight !== undefined) assert(snap.syntaxHighlight === action.syntaxHighlight, "live-syntax-highlight", `expected ${action.syntaxHighlight} got ${snap.syntaxHighlight}`);
      if (action.hideDeprecatedError !== undefined) assert(snap.hideDeprecatedError === action.hideDeprecatedError, "live-hide-deprecated-error", `expected ${action.hideDeprecatedError} got ${snap.hideDeprecatedError}`);
      if (action.callStackShowModuleNames !== undefined) assert(snap.callStackShowModuleNames === action.callStackShowModuleNames, "live-callstack-module-names", `expected ${action.callStackShowModuleNames} got ${snap.callStackShowModuleNames}`);
      if (action.outputStdout !== undefined) assert(snap.showProgramStdout === action.outputStdout, "live-output-stdout", `expected ${action.outputStdout} got ${snap.showProgramStdout}`);
      if (action.stopAtEntryDefault !== undefined) assert(snap.stopAtEntry === action.stopAtEntryDefault, "live-stop-at-entry-default", `expected ${action.stopAtEntryDefault} got ${snap.stopAtEntry}`);
      if (action.runtime !== undefined) assert(snap.runtimeSelection === action.runtime, "live-runtime-selection", `expected ${action.runtime} got ${snap.runtimeSelection}`);
      if (action.language !== undefined) {
        assert(snap.selectedLanguage === action.language, "live-evaluator-language", `expected ${action.language} got ${snap.selectedLanguage}`);
        const runtimeKey = action.runtime ?? snap.runtimeSelection;
        assert(snap.runtimeLanguages[runtimeKey] === action.language, "live-runtime-language-key", `runtime=${runtimeKey} map=${JSON.stringify(snap.runtimeLanguages)}`);
      }
    }
    if (action.op === "setEvaluatorLanguage") {
      assert(snap.selectedLanguage === action.language, "set-evaluator-language", `expected ${action.language} got ${snap.selectedLanguage}`);
      assert(snap.runtimeLanguages[snap.runtimeSelection] === action.language, "set-evaluator-language-selected-runtime-key", `runtime=${snap.runtimeSelection} map=${JSON.stringify(snap.runtimeLanguages)}`);
    }
    if (action.op === "storeProgramOptions") {
      assert(snap.cacheAddress === (action.address ?? "127.0.0.1"), "cache-connection-address", `address=${snap.cacheAddress}`);
      assert(snap.cachePort === (action.port ?? 55555), "cache-connection-port", `port=${snap.cachePort}`);
      assert(snap.cacheSuspended === (action.suspended ?? true), "cache-process-suspended", `suspended=${snap.cacheSuspended}`);
      assert(snap.cacheMono === (action.mono ?? "/usr/bin/mono"), "cache-mono-executable", `mono=${snap.cacheMono}`);
      assert(snap.cacheEngine === (action.engine ?? "Unity Connect"), "cache-engine-id", `engine=${snap.cacheEngine}`);
    }
    if (action.op === "disassemble") {
      assert(snap.disassemblyCount > 0, "disassembly-has-rows", `count=${snap.disassemblyCount}`);
      if (snap.disassemblerAddLabels) assert(snap.disassemblyRows.some((r) => r.kind === "Label"), "disassembly-add-labels", `rows=${JSON.stringify(snap.disassemblyRows)}`);
      if (snap.disassemblerAddLabels && snap.disassemblerBlankLines) assert(snap.disassemblyRows.some((r) => r.kind === "Blank"), "disassembly-blank-between-blocks", `rows=${JSON.stringify(snap.disassemblyRows)}`);
      if (snap.disassemblerShowAddress) assert(snap.disassemblyRows.some((r) => r.address.startsWith("0x")), "disassembly-address", `rows=${JSON.stringify(snap.disassemblyRows)}`);
      if (snap.disassemblerShowBytes) assert(snap.disassemblyRows.some((r) => r.bytes.length > 0), "disassembly-bytes", `rows=${JSON.stringify(snap.disassemblyRows)}`);
    }
    if (action.op === "updateDisassembler") {
      if (action.showAddress !== undefined) assert(snap.disassemblyShowAddress === action.showAddress, "disassembler-show-address", `expected ${action.showAddress} got ${snap.disassemblyShowAddress}`);
      if (action.showBytes !== undefined) assert(snap.disassemblyShowBytes === action.showBytes, "disassembler-show-bytes", `expected ${action.showBytes} got ${snap.disassemblyShowBytes}`);
      if (action.addLabels === false) assert(!snap.disassemblyRows.some((r) => r.kind === "Label"), "disassembler-no-labels", `rows=${JSON.stringify(snap.disassemblyRows)}`);
      if (action.blankLines === false) assert(!snap.disassemblyRows.some((r) => r.kind === "Blank"), "disassembler-no-blank-lines", `rows=${JSON.stringify(snap.disassemblyRows)}`);
      if (action.showAddress === false) assert(snap.disassemblyRows.every((r) => r.address === ""), "disassembler-address-hidden", `rows=${JSON.stringify(snap.disassemblyRows)}`);
      if (action.showBytes === false) assert(snap.disassemblyRows.every((r) => r.bytes === ""), "disassembler-bytes-hidden", `rows=${JSON.stringify(snap.disassemblyRows)}`);
    }
    if (action.op === "showFrameDisassembly") {
      if (!snap.disassemblerShowILCode && snap.disassemblyStatus.includes("Show IL code is off")) {
        assert(!snap.disassemblyManagedIL, "il-fallback-disabled", `managedIL=${snap.disassemblyManagedIL}`);
      }
    }
    if (action.op === "toggleModules") {
      assert(snap.modulesPane === action.value, "modules-pane-toggle", `expected ${action.value} got ${snap.modulesPane}`);
      if (action.value) assert(snap.modulesVmPresent, "modules-vm-created", "ModulesViewModel is null");
    }
    if (action.op === "addModule") {
      assert(snap.moduleNames.includes(action.name), "module-added", `names=${snap.moduleNames.join(",")}`);
    }
    if (action.op === "addModuleBreakpoint") {
      assert(snap.moduleBreakpoints.some((b) => b.name === action.name), "module-breakpoint-added", `bps=${JSON.stringify(snap.moduleBreakpoints)}`);
    }
    if (action.op === "editModuleBreakpoint") {
      if ((w.state.before?.moduleBreakpoints.length ?? 0) > 0) {
        assert(snap.moduleBreakpoints.some((b) => b.name === action.name && b.process === action.process && b.domain === action.domain), "module-breakpoint-renamed", `bps=${JSON.stringify(snap.moduleBreakpoints)}`);
      }
    }
    if (action.op === "attachRequest") {
      assert(snap.lastAttachPid === action.pid, "attach-pid", `pid=${snap.lastAttachPid}`);
      assert(snap.lastAttachEngine === (action.engine ?? "Unity Connect"), "attach-engine", `engine=${snap.lastAttachEngine}`);
      assert(snap.lastAttachAddress === (action.address ?? "127.0.0.1"), "attach-address", `address=${snap.lastAttachAddress}`);
      assert(snap.lastAttachPort === (action.port ?? 55555), "attach-port", `port=${snap.lastAttachPort}`);
      assert(snap.lastAttachSuspended === (action.suspended ?? true), "attach-suspended", `suspended=${snap.lastAttachSuspended}`);
      assert(snap.lastAttachMono === (action.mono ?? "/usr/bin/mono"), "attach-mono", `mono=${snap.lastAttachMono}`);
    }
    if (action.op === "reloadAllMethodBodies") {
      if (snap.canReloadAll || (w.state.before?.canReloadAll ?? false)) {
        assert(snap.reloadAllCalls.includes(action.module ?? null), "reload-all-executes", `canReloadAll=${snap.canReloadAll} calls=${JSON.stringify(snap.reloadAllCalls)}`);
      }
    }
    if (action.op === "makeObjectId") {
      const before = w.state.before;
      if (before && before.stopped && before.variableTexts.length > 0) {
        assert(snap.objectIds.some((o) => o.name === action.name && o.display.includes("{$" + o.id + "}")), "object-id-created-and-displayed", `ids=${JSON.stringify(snap.objectIds)} texts=${JSON.stringify(snap.variableTexts)}`);
      }
    }
    if (action.op === "deleteObjectId") {
      if ((w.state.before?.objectIdCount ?? 0) > 0) {
        assert(snap.objectIds.length === 0, "object-id-deleted", `ids=${JSON.stringify(snap.objectIds)}`);
      }
    }
    if (action.op === "evaluate") {
      if (action.expression === "$1" && snap.objectIds.length > 0) {
        assert(snap.evaluateSuccess, "object-id-evaluates", `result=${snap.evaluateResult} error=${snap.evaluateIsError}`);
      }
      if (action.expression === "$1" && snap.objectIds.length === 0 && (w.state.before?.stopped ?? false)) {
        assert(snap.evaluateIsError, "unknown-object-id-errors", `result=${snap.evaluateResult} success=${snap.evaluateSuccess}`);
      }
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
