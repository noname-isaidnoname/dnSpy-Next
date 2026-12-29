import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: ReplHistory from src/DnSpy.App/ViewModels/ReplHistory.cs, driven
// through tests/DnSpy.App.TearHost. Covers the bounded ring buffer, selection resets and
// previous/next incremental search walking.
type Act =
  | { op: "add" }
  | { op: "prev" }
  | { op: "next" }
  | { op: "prevSearch"; text: string }
  | { op: "nextSearch"; text: string }
  | { op: "resetSelection" }
  | { op: "clear" };
type Snap = {
  ok: boolean;
  count: number;
  canSelectPrevious: boolean;
  canSelectNext: boolean;
  selectedCommand: string | null;
  items: string[];
  moved?: boolean;
  added?: string;
};
interface State {
  lastSelected: string | null;
}

const SEARCH = "cmd-5";
const SEED = Array.from({ length: 100 }, (_, i) => "cmd-" + i);

const repl = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "replReset", commands: SEED });
    if (!reply.ok) throw new Error("repl reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "add") reply = await app.harness.request({ op: "replAdd" });
    else if (action.op === "prev") reply = await app.harness.request({ op: "replPrev" });
    else if (action.op === "next") reply = await app.harness.request({ op: "replNext" });
    else if (action.op === "prevSearch") reply = await app.harness.request({ op: "replPrev", text: action.text });
    else if (action.op === "nextSearch") reply = await app.harness.request({ op: "replNext", text: action.text });
    else if (action.op === "resetSelection") reply = await app.harness.request({ op: "replResetSelection" });
    else reply = await app.harness.request({ op: "replClear" });
    if (!reply.ok) throw new Error("repl action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "replSnapshot" })) as Snap,
});

export default test<Act, State, { repl: typeof repl }>({
  id: "repl-history-ring-search",
  maxSteps: 10,
  hosts: { repl },
  state: () => ({ lastSelected: null }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "add" }, 2),
      choice<Act>({ op: "prev" }, 3),
      choice<Act>({ op: "next" }, 2),
      choice<Act>({ op: "prevSearch", text: SEARCH }, 2),
      choice<Act>({ op: "nextSearch", text: SEARCH }, 1),
      choice<Act>({ op: "resetSelection" }, 1),
      choice<Act>({ op: "clear" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.repl.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const items = snap.items;
    const selected = snap.selectedCommand;
    const prev = w.state.lastSelected;
    const prevIndex = prev === null ? -1 : items.indexOf(prev);
    const newIndex = selected === null ? -1 : items.indexOf(selected);

    if (action.op === "add") {
      assert(snap.count <= 100, "add-stays-bounded", `history grew past capacity: ${snap.count}`);
      assert(items.length === snap.count, "items-match-count", `items=${items.length} count=${snap.count}`);
      assert(items.length > 0 && items[items.length - 1] === snap.added, "add-appends-newest", `last=${items[items.length - 1]} added=${snap.added}`);
      assert(selected === null, "add-clears-selection", `selection stayed ${selected}`);
    } else if (action.op === "resetSelection") {
      assert(selected === null, "reset-clears-selection", `selection stayed ${selected}`);
    } else if (action.op === "clear") {
      assert(snap.count === 0 && items.length === 0, "clear-empties-history", `count=${snap.count} items=${items.length}`);
      assert(selected === null, "clear-clears-selection", `selection stayed ${selected}`);
    } else if (action.op === "prev") {
      if (snap.moved) {
        assert(selected !== null, "prev-selects-command", "SelectPrevious returned true without a selection");
        if (prev === null) {
          assert(newIndex === items.length - 1, "prev-from-unselected-picks-newest", `index=${newIndex} len=${items.length}`);
        } else {
          assert(newIndex === prevIndex - 1, "prev-walks-backward", `prev=${prevIndex} new=${newIndex}`);
        }
      } else {
        assert(selected === prev, "failed-prev-keeps-selection", `prev=${prev} selected=${selected}`);
        assert(prevIndex <= 0, "prev-fails-only-at-oldest", `failed prev from index ${prevIndex} of ${items.length}`);
      }
    } else if (action.op === "next") {
      if (snap.moved) {
        assert(prev !== null && selected !== null && newIndex === prevIndex + 1, "next-walks-forward", `prev=${prevIndex} new=${newIndex}`);
      } else {
        assert(selected === prev, "failed-next-keeps-selection", `prev=${prev} selected=${selected}`);
        assert(prev === null || prevIndex === items.length - 1, "next-fails-at-newest", `failed next from index ${prevIndex} of ${items.length}`);
      }
    } else if (action.op === "prevSearch" || action.op === "nextSearch") {
      if (snap.moved) {
        assert(selected !== null && selected.includes(action.text), "search-selects-matching-command", `selected=${selected}`);
        if (action.op === "prevSearch") {
          if (prev === null) {
            let expected = -1;
            for (let i = 0; i < items.length; i++) if (items[i].includes(action.text)) expected = i;
            assert(newIndex === expected, "search-prev-from-unselected-picks-newest-match", `got ${newIndex}, expected ${expected}`);
          } else {
            assert(newIndex < prevIndex, "search-prev-walks-backward", `prev=${prevIndex} new=${newIndex}`);
          }
        } else {
          assert(prev !== null && newIndex > prevIndex, "search-next-walks-forward", `prev=${prevIndex} new=${newIndex}`);
        }
      } else {
        assert(selected === prev, "failed-search-keeps-selection", `prev=${prev} selected=${selected}`);
        if (prev === null) {
          if (action.op === "prevSearch")
            assert(!items.some(i => i.includes(action.text)), "search-fails-from-unselected-only-without-matches", `unselected failed with a matching item present`);
        } else if (action.op === "nextSearch") {
          let hasForward = false;
          for (let i = prevIndex + 1; i < items.length; i++) if (items[i].includes(action.text)) hasForward = true;
          assert(!hasForward, "search-next-fails-only-without-forward-match", `prevIndex=${prevIndex} len=${items.length}`);
        } else {
          let hasBackward = false;
          for (let i = 0; i < prevIndex; i++) if (items[i].includes(action.text)) hasBackward = true;
          assert(!hasBackward, "search-prev-fails-only-without-backward-match", `prevIndex=${prevIndex} len=${items.length}`);
        }
      }
    }
    w.state.lastSelected = selected;
  },
  check(w) {
    const snap = w.snapshots.repl;
    assert(snap.count <= 100 && snap.items.length === snap.count, "ring-length-invariant", `count=${snap.count} items=${snap.items.length}`);
    assert(snap.canSelectPrevious === (snap.count > 0), "can-previous-matches-history", `count=${snap.count} canPrev=${snap.canSelectPrevious}`);
    assert(snap.canSelectNext === (snap.count > 0 && snap.selectedCommand !== null), "can-next-matches-selection", `canNext=${snap.canSelectNext} selected=${snap.selectedCommand}`);
    assert(snap.selectedCommand === null || snap.items.includes(snap.selectedCommand), "selection-belongs-to-history", `selected=${snap.selectedCommand}`);
    w.collect(snap.selectedCommand === null ? "none" : "selected");
  },
});
