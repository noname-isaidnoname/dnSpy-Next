import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: CodeDocumentView hex save-selection integration and incremental search
// state (tests/DnSpy.App.TearHost hosts the sample assembly hex document in CodeDocumentView).
type Act =
  | { op: "select"; offset: number; length: number }
  | { op: "saveSelection" }
  | { op: "incrementalBegin" }
  | { op: "incrementalQuery"; query: string }
  | { op: "incrementalCommit" }
  | { op: "incrementalCancel" };

type Snap = {
  ok: boolean;
  selectionBytes: string;
  selectionStart: number;
  selectionEnd: number;
  hexSelectionStart: number;
  hexSelectionEnd: number;
  hasSelection: boolean;
  incremental: boolean;
  matches: number;
  activeSearchOffset: number;
  caret: number;
  searchStatus: string;
  saved?: boolean;
  savedHex?: string;
};

interface State {
  selectionBytes: string;
  selectionStart: number;
  selectionEnd: number;
  hasSelection: boolean;
  incremental: boolean;
  originalStart: number;
  originalEnd: number;
  originalHasSelection: boolean;
  originalBytes: string;
  saved: boolean;
  savedHex: string;
  lastQuery: string;
}

const he = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "heReset" });
    if (!reply.ok) throw new Error("hex editor reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "select") reply = await app.harness.request({ op: "heSelect", offset: action.offset, length: action.length });
    else if (action.op === "saveSelection") reply = await app.harness.request({ op: "heSaveSelection" });
    else if (action.op === "incrementalBegin") reply = await app.harness.request({ op: "heIncrementalBegin" });
    else if (action.op === "incrementalQuery") reply = await app.harness.request({ op: "heIncrementalQuery", query: action.query });
    else if (action.op === "incrementalCommit") reply = await app.harness.request({ op: "heIncrementalCommit" });
    else reply = await app.harness.request({ op: "heIncrementalCancel" });
    if (!reply.ok) throw new Error("hex editor action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "heSnapshot" })) as Snap,
});

export default test<Act, State, { he: typeof he }>({
  id: "hex-save-selection-incremental-search",
  maxSteps: 10,
  hosts: { he },
  state: () => ({
    selectionBytes: "",
    selectionStart: 0,
    selectionEnd: 0,
    hasSelection: false,
    incremental: false,
    originalStart: 0,
    originalEnd: 0,
    originalHasSelection: false,
    originalBytes: "",
    saved: false,
    savedHex: "",
    lastQuery: "",
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "select", offset: 0, length: 8 }, 2),
      choice<Act>({ op: "select", offset: 16, length: 4 }, 2),
      choice<Act>({ op: "select", offset: 64, length: 1 }, 1),
      choice<Act>({ op: "saveSelection" }, 2),
      choice<Act>({ op: "incrementalBegin" }, 2),
      choice<Act>({ op: "incrementalQuery", query: "MZ" }, 2),
      choice<Act>({ op: "incrementalQuery", query: "ZZZZZZZZ" }, 1),
      choice<Act>({ op: "incrementalQuery", query: "" }, 1),
      choice<Act>({ op: "incrementalCommit" }, 1),
      choice<Act>({ op: "incrementalCancel" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.he.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const n = w.state;
    if (action.op === "select") {
      if (action.length > 0) {
        assert(snap.hasSelection === true, "select-has-selection", "hasSelection=false");
        assert(snap.selectionStart === action.offset, "select-start", `${snap.selectionStart} != ${action.offset}`);
        assert(snap.selectionEnd === action.offset + action.length - 1, "select-end", `${snap.selectionEnd}`);
        assert(snap.selectionBytes.length === action.length * 2, "select-snapshot-bytes", `len=${snap.selectionBytes.length}`);
        assert(snap.hexSelectionStart === action.offset && snap.hexSelectionEnd === action.offset + action.length - 1, "select-view-sync", `${snap.hexSelectionStart}..${snap.hexSelectionEnd}`);
      } else {
        assert(snap.hasSelection === false, "zero-length-clears-selection", "hasSelection=true");
      }
    } else if (action.op === "saveSelection") {
      if (snap.selectionBytes.length > 0) {
        assert(snap.saved === true, "save-selection-succeeds", "saved=false");
        assert(snap.savedHex === snap.selectionBytes, "save-selection-bytes", `${snap.savedHex} != ${snap.selectionBytes}`);
        n.saved = true;
        n.savedHex = snap.savedHex ?? "";
      } else {
        assert(snap.saved === false, "save-without-selection-fails", "saved=true");
      }
    } else if (action.op === "incrementalBegin") {
      assert(snap.incremental === true, "incremental-begin", "incremental=false");
      n.originalStart = snap.hexSelectionStart;
      n.originalEnd = snap.hexSelectionEnd;
      n.originalHasSelection = snap.hasSelection;
      n.originalBytes = snap.selectionBytes;
      n.lastQuery = "";
    } else if (action.op === "incrementalQuery") {
      if (!n.incremental) {
        assert(snap.incremental === false, "inactive-query-keeps-inactive", "incremental=true");
      } else {
      assert(snap.incremental === true, "incremental-query-active", "incremental=false");
      if (action.query === "MZ") {
        assert(snap.matches > 0, "incremental-finds-mz", `matches=${snap.matches}`);
        assert(snap.activeSearchOffset >= 0, "incremental-active-match", `offset=${snap.activeSearchOffset}`);
        assert(snap.hasSelection === true, "incremental-selects-match", "no selection");
      } else if (action.query === "ZZZZZZZZ") {
        assert(snap.matches === 0, "incremental-no-match", `matches=${snap.matches}`);
        assert(snap.activeSearchOffset === -1, "incremental-no-active", String(snap.activeSearchOffset));
        assert(snap.searchStatus === "No matches", "incremental-no-match-status", snap.searchStatus);
      } else if (action.query === "" && n.lastQuery !== "") {
        assert(snap.hasSelection === n.originalHasSelection, "incremental-empty-restores-selection", `has=${snap.hasSelection} orig=${n.originalHasSelection}`);
        assert(snap.selectionBytes === n.originalBytes, "incremental-empty-restores-bytes", `${snap.selectionBytes} != ${n.originalBytes}`);
      }
      }
      n.lastQuery = action.query;
    } else if (action.op === "incrementalCommit") {
      if (n.incremental) assert(snap.incremental === false, "incremental-commit-closes", "still active");
      n.incremental = false;
    } else if (action.op === "incrementalCancel") {
      if (n.incremental) {
        assert(snap.incremental === false, "incremental-cancel-closes", "still active");
        assert(snap.hasSelection === n.originalHasSelection, "incremental-cancel-restores-selection", `has=${snap.hasSelection} orig=${n.originalHasSelection}`);
        assert(snap.selectionBytes === n.originalBytes, "incremental-cancel-restores-bytes", `${snap.selectionBytes} != ${n.originalBytes}`);
        assert(snap.hexSelectionStart === n.originalStart, "incremental-cancel-restores-start", `${snap.hexSelectionStart} != ${n.originalStart}`);
        assert(snap.hexSelectionEnd === n.originalEnd, "incremental-cancel-restores-end", `${snap.hexSelectionEnd} != ${n.originalEnd}`);
      }
      n.incremental = false;
    }
    if (action.op === "incrementalBegin" || action.op === "incrementalQuery" || action.op === "incrementalCommit" || action.op === "incrementalCancel")
      n.incremental = snap.incremental;
    n.selectionBytes = snap.selectionBytes;
    n.selectionStart = snap.selectionStart;
    n.selectionEnd = snap.selectionEnd;
    n.hasSelection = snap.hasSelection;
  },
  check(w) {
    const snap = w.snapshots.he;
    assert(snap.incremental === w.state.incremental, "incremental-matches-oracle", `${snap.incremental} != ${w.state.incremental}`);
    assert(snap.selectionBytes === w.state.selectionBytes, "selection-bytes-match-oracle", "selection snapshot diverged");
    assert(snap.hasSelection === w.state.hasSelection, "selection-flag-matches-oracle", `${snap.hasSelection} != ${w.state.hasSelection}`);
    assert((snap.selectionBytes.length % 2) === 0, "selection-hex-even", String(snap.selectionBytes.length));
    w.collect(snap.incremental ? "incremental" : snap.hasSelection ? "selected" : "idle");
  },
});
