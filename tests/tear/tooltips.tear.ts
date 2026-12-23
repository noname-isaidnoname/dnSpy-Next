import { assert, choice, expect, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: the headless Avalonia CodeView tooltip hover state machine
// (tests/DnSpy.App.TearHost drives the actual CodeView + Popup implementation).
const SAMPLE = [
  "class Demo",
  "{",
  "    int alpha = 1;",
  "    int beta = 2;",
  "    string link = \"https://example.com/path\";",
  "}",
];
const URL_TEXT = "https://example.com/path";
const URL_LINE = 4;
const URL_COL = SAMPLE[URL_LINE].indexOf(URL_TEXT);
const EXPECTED_HEADER: Record<string, string> = {
  alpha: "alpha",
  beta: "beta",
  url: URL_TEXT,
};

type SymbolId = "alpha" | "beta" | "url" | null;
type Act =
  | { op: "move"; line: number; column: number; symbol: SymbolId }
  | { op: "hoverTick" }
  | { op: "leave" }
  | { op: "click"; line: number; column: number; symbol: SymbolId };
type Snap = { open: boolean; header: string | null; kind: string | null; text: string | null };
interface State {
  // Oracle for what is on screen after the last reply: which symbol's tooltip is visible,
  // and which symbol has a pending hover waiting for the delayed hover tick.
  openSymbol: SymbolId;
  pendingSymbol: SymbolId;
}

const view = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "reset", hoverDelayMs: 20 });
    if (!reply.ok) throw new Error("harness reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "move") {
      reply = await app.harness.request({ op: "move", line: action.line, column: action.column });
    } else if (action.op === "leave") {
      reply = await app.harness.request({ op: "leave" });
    } else if (action.op === "click") {
      reply = await app.harness.request({ op: "click", line: action.line, column: action.column });
    } else {
      reply = await app.harness.request({ op: "hoverTick" });
    }
    if (!reply.ok) throw new Error("harness action failed: " + JSON.stringify(reply));
    return await app.harness.request({ op: "snapshot" }) as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "snapshot" })) as Snap,
});

const moveAlpha = (column: number): Act => ({ op: "move", line: 2, column, symbol: "alpha" });
const moveBeta = (column: number): Act => ({ op: "move", line: 3, column, symbol: "beta" });
const moveUrl = (column: number): Act => ({ op: "move", line: URL_LINE, column, symbol: "url" });
const moveNone = (): Act => ({ op: "move", line: 2, column: 14, symbol: null });

export default test<Act, State, { view: typeof view }>({
  id: "codeview-tooltip-hover",
  maxSteps: 10,
  hosts: { view },
  state: () => ({ openSymbol: null, pendingSymbol: null }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>(moveAlpha(9), 2),
      choice<Act>(moveAlpha(12), 2),
      choice<Act>(moveBeta(9), 2),
      choice<Act>(moveUrl(URL_COL + 2), 2),
      choice<Act>(moveUrl(URL_COL + 18), 2),
      choice<Act>(moveNone(), 1),
      choice<Act>({ op: "hoverTick" }, 3),
      choice<Act>({ op: "leave" }, 1),
      choice<Act>({ op: "click", line: 2, column: 9, symbol: "alpha" }, 1),
    ];
  },
  act(w, action) {
    if (action.op === "move") {
      w.hosts.view.send(action);
    } else if (action.op === "leave") {
      w.hosts.view.send(action);
    } else if (action.op === "click") {
      w.hosts.view.send(action);
    } else {
      w.hosts.view.send(action);
    }
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "move") {
      if (w.state.openSymbol !== null) {
        if (action.symbol === w.state.openSymbol) {
          assert(snap.open, "same-symbol-move-keeps-tooltip", `${action.symbol} tooltip closed while moving inside the same symbol`);
          assert(
            snap.header === EXPECTED_HEADER[action.symbol],
            "same-symbol-move-keeps-header",
            `expected header ${EXPECTED_HEADER[action.symbol]}, got ${snap.header}`,
          );
        } else {
          assert(!snap.open, "leaving-symbol-closes-tooltip", `tooltip stayed open after moving from ${w.state.openSymbol} to ${action.symbol}`);
          w.state.openSymbol = null;
          w.state.pendingSymbol = action.symbol;
        }
      } else {
        assert(!snap.open, "hover-is-delayed", `tooltip opened immediately on move to ${action.symbol}`);
        w.state.pendingSymbol = action.symbol;
      }
    } else if (action.op === "hoverTick") {
      if (w.state.openSymbol !== null) {
        // A stray timer tick must not close or replace an already-open tooltip.
        assert(snap.open, "hover-tick-keeps-open-tooltip", `hover tick closed open ${w.state.openSymbol} tooltip`);
        assert(snap.header === EXPECTED_HEADER[w.state.openSymbol], "hover-tick-keeps-open-tooltip", `open header changed to ${snap.header}`);
      } else if (snap.open) {
        const symbol = (Object.entries(EXPECTED_HEADER).find(([, header]) => header === snap.header)?.[0] as SymbolId) ?? null;
        assert(symbol === w.state.pendingSymbol, "hover-tick-opens-pending-symbol", `opened ${snap.header}, expected pending ${w.state.pendingSymbol}`);
        w.state.openSymbol = w.state.pendingSymbol;
        w.state.pendingSymbol = null;
      } else {
        assert(w.state.pendingSymbol === null, "hover-tick-opens-pending-symbol", `hover tick left ${w.state.pendingSymbol} closed`);
      }
    } else if (action.op === "leave") {
      assert(!snap.open, "leave-closes-tooltip", "tooltip stayed open after pointer left");
      w.state.openSymbol = null;
      w.state.pendingSymbol = null;
    } else if (action.op === "click") {
      assert(!snap.open, "click-closes-tooltip", "tooltip stayed open after click");
      w.state.openSymbol = null;
      w.state.pendingSymbol = null;
    }
  },
  check(w) {
    const snap = w.snapshots.view;
    if (snap.open) {
      assert(snap.header && snap.header.length > 0, "open-tooltip-has-header", "open tooltip has no header");
    }
    assert(
      snap.open === (w.state.openSymbol !== null),
      "snapshot-matches-oracle",
      `open=${snap.open} header=${snap.header} expected=${w.state.openSymbol}`,
    );
    if (w.state.openSymbol !== null) {
      assert(snap.header === EXPECTED_HEADER[w.state.openSymbol], "open-tooltip-header", `expected ${EXPECTED_HEADER[w.state.openSymbol]}, got ${snap.header}`);
    }
    w.collect(snap.open ? "open" : "closed");
  },
});
