import { assert, choice, expect, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: headless Avalonia CodeView glyph-margin tooltip popup lifecycle
// (tests/DnSpy.App.TearHost drives the actual CodeView with a breakpoint glyph marker).
type Act =
  | { op: "moveGlyph"; line: number }
  | { op: "moveText" }
  | { op: "leave" }
  | { op: "glyphTick" }
  | { op: "glyphHideTick" };
type Snap = { glyphOpen: boolean; glyphText: string | null; open: boolean; header: string | null };
interface State {
  // Oracle for the popup/allowed grace window: glyphOpen = popup expected visible;
  // pendingGlyph = hover delay running; hideArmed = pointer left the glyph while popup open.
  glyphOpen: boolean;
  pendingGlyph: boolean;
  hideArmed: boolean;
}

const GLYPH_TEXT = "Breakpoint at line 3";

const view = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "reset", hoverDelayMs: 20 });
    if (!reply.ok) throw new Error("harness reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "moveGlyph") {
      reply = await app.harness.request({ op: "moveGlyph", line: action.line });
    } else if (action.op === "moveText") {
      reply = await app.harness.request({ op: "move", line: 2, column: 9 });
    } else if (action.op === "leave") {
      reply = await app.harness.request({ op: "leave" });
    } else if (action.op === "glyphTick") {
      reply = await app.harness.request({ op: "glyphTick" });
    } else {
      reply = await app.harness.request({ op: "glyphHideTick" });
    }
    if (!reply.ok) throw new Error("harness action failed: " + JSON.stringify(reply));
    return await app.harness.request({ op: "snapshot" }) as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "snapshot" })) as Snap,
});

export default test<Act, State, { view: typeof view }>({
  id: "codeview-glyph-tooltip-hover",
  maxSteps: 10,
  hosts: { view },
  state: () => ({ glyphOpen: false, pendingGlyph: false, hideArmed: false }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "moveGlyph", line: 3 }, 3),
      choice<Act>({ op: "moveGlyph", line: 4 }, 1),
      choice<Act>({ op: "moveText" }, 2),
      choice<Act>({ op: "leave" }, 2),
      choice<Act>({ op: "glyphTick" }, 3),
      choice<Act>({ op: "glyphHideTick" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.view.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "moveGlyph") {
      if (action.line === 3) {
        if (w.state.glyphOpen) {
          assert(snap.glyphOpen, "same-glyph-keeps-popup", "glyph popup closed while hovering the same marker");
          assert(snap.glyphText === GLYPH_TEXT, "same-glyph-text", `unexpected glyph text ${snap.glyphText}`);
          w.state.hideArmed = false; // returning to the marker cancels the hide grace timer
        } else {
          assert(!snap.glyphOpen, "glyph-hover-is-delayed", "glyph popup opened immediately without hover delay");
          w.state.pendingGlyph = true;
        }
      } else {
        assert(!snap.glyphOpen, "empty-glyph-closes-popup", "glyph popup stayed open over a line without a marker");
        w.state.glyphOpen = false;
        w.state.pendingGlyph = false;
        w.state.hideArmed = false;
      }
    } else if (action.op === "moveText" || action.op === "leave") {
      if (w.state.glyphOpen) {
        // The popup must survive pointer exit long enough to reach its action buttons;
        // only the hide timer tick closes it.
        assert(snap.glyphOpen, "pointer-exit-keeps-glyph-popup", "glyph popup closed immediately when the pointer left the glyph");
        assert(snap.glyphText === GLYPH_TEXT, "pointer-exit-keeps-glyph-text", `unexpected glyph text ${snap.glyphText}`);
        w.state.hideArmed = true;
      } else {
        assert(!snap.glyphOpen, "glyph-popup-stays-closed", "glyph popup opened without a hover tick");
        w.state.hideArmed = false;
      }
      w.state.pendingGlyph = false;
    } else if (action.op === "glyphTick") {
      if (w.state.glyphOpen) {
        assert(snap.glyphOpen, "glyph-tick-keeps-open", "glyph hover tick closed the open popup");
      } else if (snap.glyphOpen) {
        assert(w.state.pendingGlyph, "glyph-tick-opens-pending", "glyph popup opened without a pending glyph hover");
        assert(snap.glyphText === GLYPH_TEXT, "glyph-tick-text", `unexpected glyph text ${snap.glyphText}`);
        w.state.glyphOpen = true;
        w.state.pendingGlyph = false;
        w.state.hideArmed = false;
      } else {
        assert(!w.state.pendingGlyph, "glyph-tick-opens-pending", "glyph hover tick left pending marker closed");
      }
    } else if (action.op === "glyphHideTick") {
      if (w.state.hideArmed) {
        assert(!snap.glyphOpen, "hide-tick-closes-popup", "glyph hide timer tick left the popup open");
        w.state.glyphOpen = false;
        w.state.hideArmed = false;
      } else if (w.state.glyphOpen) {
        assert(snap.glyphOpen, "hide-tick-when-not-armed-keeps-popup", "glyph popup closed despite no armed hide timer");
      } else {
        assert(!snap.glyphOpen, "hide-tick-keeps-closed", "glyph hide tick opened a closed popup");
      }
    }
  },
  check(w) {
    const snap = w.snapshots.view;
    assert(snap.glyphOpen === w.state.glyphOpen, "glyph-snapshot-matches-oracle", `open=${snap.glyphOpen} expected=${w.state.glyphOpen}`);
    if (snap.glyphOpen) {
      assert(snap.glyphText === GLYPH_TEXT, "open-glyph-text", `expected ${GLYPH_TEXT}, got ${snap.glyphText}`);
    }
    w.collect(snap.glyphOpen ? "open" : "closed");
  },
});
