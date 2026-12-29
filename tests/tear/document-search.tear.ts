import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: CodeDocumentViewModel + CodeDocumentView find/replace, incremental
// search, selection-driven Ctrl+F3 and viewer undo/redo/revert state, driven through
// tests/DnSpy.App.TearHost.
const INITIAL = "alpha beta alpha gamma\nalpha beta alpha\n";

type Act =
  | { op: "configureFind" }
  | { op: "replaceNext" }
  | { op: "replaceAll" }
  | { op: "undo" }
  | { op: "redo" }
  | { op: "revert" }
  | { op: "selectFirst" }
  | { op: "findSelectedBackward" }
  | { op: "findSelectedForward" }
  | { op: "openIncrementalBackward"; query?: string }
  | { op: "openIncrementalForward"; query?: string }
  | { op: "acceptIncremental"; forward: boolean }
  | { op: "cancelIncremental" };
type Snap = {
  ok: boolean;
  text: string;
  originalText: string;
  modified: boolean;
  tabTitle: string;
  lineCount: number;
  findQuery: string;
  replaceText: string;
  findMatchCase: boolean;
  findWholeWord: boolean;
  findUseRegex: boolean;
  matches: number;
  activeIndex: number;
  findStatus: string;
  isFindVisible: boolean;
  isIncrementalSearchActive: boolean;
  incrementalForward: boolean;
  canUndo: boolean;
  canRedo: boolean;
  caretLine: number;
  caretColumn: number;
  viewerCaretLine: number;
  viewerCaretColumn: number;
  selectedText: string;
  hasSelection: boolean;
  replaced?: number;
  moved?: boolean;
  accepted?: boolean;
};
interface State {
  text: string;
  canUndo: boolean;
  canRedo: boolean;
  activeIndex: number;
  matches: number;
  incremental: boolean;
  selectedFirst: boolean;
  caretLine: number;
  caretColumn: number;
}

const countAlpha = (text: string) => text.split("alpha").length - 1;

const doc = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "docReset" });
    if (!reply.ok) throw new Error("document reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "configureFind") {
      reply = await app.harness.request({ op: "docSetFind", query: "alpha", replace: "omega", matchCase: false, wholeWord: false, useRegex: false });
    } else if (action.op === "replaceNext") {
      reply = await app.harness.request({ op: "docReplaceNext" });
    } else if (action.op === "replaceAll") {
      reply = await app.harness.request({ op: "docReplaceAll" });
    } else if (action.op === "undo") {
      reply = await app.harness.request({ op: "docUndo" });
    } else if (action.op === "redo") {
      reply = await app.harness.request({ op: "docRedo" });
    } else if (action.op === "revert") {
      reply = await app.harness.request({ op: "docRevert" });
    } else if (action.op === "selectFirst") {
      reply = await app.harness.request({ op: "docSelectRange", startLine: 1, startColumn: 1, endLine: 1, endColumn: 6 });
    } else if (action.op === "findSelectedBackward") {
      reply = await app.harness.request({ op: "docFindSelected", forward: false });
    } else if (action.op === "findSelectedForward") {
      reply = await app.harness.request({ op: "docFindSelected", forward: true });
    } else if (action.op === "openIncrementalBackward") {
      reply = await app.harness.request({ op: "docOpenIncremental", forward: false, query: action.query });
    } else if (action.op === "openIncrementalForward") {
      reply = await app.harness.request({ op: "docOpenIncremental", forward: true, query: action.query });
    } else if (action.op === "acceptIncremental") {
      reply = await app.harness.request({ op: "docAcceptIncremental", forward: action.forward });
    } else {
      reply = await app.harness.request({ op: "docCancelIncremental" });
    }
    if (!reply.ok) throw new Error("document action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "docSnapshot" })) as Snap,
});

export default test<Act, State, { doc: typeof doc }>({
  id: "document-find-replace-incremental",
  maxSteps: 10,
  hosts: { doc },
  state: () => ({ text: INITIAL, canUndo: false, canRedo: false, activeIndex: -1, matches: 0, incremental: false, selectedFirst: false, caretLine: 1, caretColumn: 1 }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "configureFind" }, 1),
      choice<Act>({ op: "replaceNext" }, 2),
      choice<Act>({ op: "replaceAll" }, 1),
      choice<Act>({ op: "undo" }, 1),
      choice<Act>({ op: "redo" }, 1),
      choice<Act>({ op: "revert" }, 1),
      choice<Act>({ op: "selectFirst" }, 1),
      choice<Act>({ op: "findSelectedBackward" }, 2),
      choice<Act>({ op: "findSelectedForward" }, 1),
      choice<Act>({ op: "openIncrementalBackward", query: "alpha" }, 2),
      choice<Act>({ op: "openIncrementalBackward" }, 2),
      choice<Act>({ op: "openIncrementalForward", query: "alpha" }, 1),
      choice<Act>({ op: "openIncrementalForward" }, 1),
      choice<Act>({ op: "acceptIncremental", forward: true }, 1),
      choice<Act>({ op: "cancelIncremental" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.doc.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const prevText = w.state.text;
    const prevUndo = w.state.canUndo;
    const prevRedo = w.state.canRedo;
    const prevActive = w.state.activeIndex;
    const prevMatches = w.state.matches;
    const wasIncremental = w.state.incremental;

    if (action.op === "configureFind") {
      assert(snap.findQuery === "alpha" && snap.replaceText === "omega", "configure-find-values", `query=${snap.findQuery} replace=${snap.replaceText}`);
      assert(snap.findMatchCase === false && snap.findWholeWord === false && snap.findUseRegex === false, "configure-find-options", "find options not cleared");
      assert(snap.matches === countAlpha(snap.text), "configure-find-matches", `matches=${snap.matches} text=${JSON.stringify(snap.text)}`);
    } else if (action.op === "replaceNext") {
      if (snap.findQuery === "alpha" && snap.replaceText === "omega") {
        const expectedCount = countAlpha(prevText);
        if (expectedCount > 0) {
          assert(snap.text !== prevText, "replace-next-changes-text", "text did not change");
          assert(snap.text.length === prevText.length, "replace-next-keeps-length", `len ${prevText.length} -> ${snap.text.length}`);
          assert(countAlpha(snap.text) === expectedCount - 1, "replace-next-removes-one-match", `alpha ${expectedCount} -> ${countAlpha(snap.text)}`);
        } else {
          assert(snap.text === prevText, "replace-next-noop-without-match", "text changed without matches");
        }
      }
    } else if (action.op === "replaceAll") {
      if (snap.findQuery === "alpha" && snap.replaceText === "omega") {
        const expectedCount = countAlpha(prevText);
        assert(snap.replaced === expectedCount, "replace-all-count", `replaced=${snap.replaced} expected=${expectedCount}`);
        assert(snap.text === prevText.split("alpha").join("omega"), "replace-all-text", `text=${JSON.stringify(snap.text)}`);
      } else {
        assert(snap.replaced! >= 0, "replace-all-count-nonnegative", `replaced=${snap.replaced}`);
        if (snap.replaced === 0)
          assert(snap.text === prevText, "replace-all-zero-keeps-text", "text changed with zero replacements");
      }
    } else if (action.op === "undo") {
      assert(snap.moved === prevUndo, "undo-moved-matches-can-undo", `moved=${snap.moved} canUndo=${prevUndo}`);
      if (!snap.moved)
        assert(snap.text === prevText, "failed-undo-keeps-text", "text changed on failed undo");
      assert(snap.canRedo === true || !snap.moved, "undo-enables-redo", "successful undo left canRedo false");
    } else if (action.op === "redo") {
      assert(snap.moved === prevRedo, "redo-moved-matches-can-redo", `moved=${snap.moved} canRedo=${prevRedo}`);
      if (!snap.moved)
        assert(snap.text === prevText, "failed-redo-keeps-text", "text changed on failed redo");
      assert(snap.canUndo === true || !snap.moved, "redo-enables-undo", "successful redo left canUndo false");
    } else if (action.op === "revert") {
      assert(snap.text === INITIAL, "revert-restores-original", `text=${JSON.stringify(snap.text)}`);
      assert(snap.modified === false, "revert-clears-modified", "revert left IsModified true");
    } else if (action.op === "selectFirst") {
      assert(snap.hasSelection, "select-first-has-selection", "SelectRange left no selection");
      assert(snap.selectedText.length === 5, "select-first-length", `selected=${JSON.stringify(snap.selectedText)}`);
    } else if (action.op === "findSelectedBackward") {
      assert(snap.findQuery.length > 0, "find-selected-sets-query", "query stayed empty");
      if (snap.matches > 0) {
        assert(snap.selectedText === snap.findQuery, "find-selected-selects-match", `selected=${snap.selectedText} query=${snap.findQuery}`);
        if (w.state.selectedFirst || (w.state.caretLine === 1 && w.state.caretColumn === 1))
          assert(snap.activeIndex === snap.matches - 1, "find-selected-backward-wraps-to-last", `active=${snap.activeIndex} matches=${snap.matches}`);
        else
          assert(snap.activeIndex >= 0 && snap.activeIndex < snap.matches, "find-selected-backward-in-range", `active=${snap.activeIndex} matches=${snap.matches}`);
      } else {
        assert(snap.activeIndex === -1, "find-selected-no-match-clears-active", `active=${snap.activeIndex}`);
      }
    } else if (action.op === "findSelectedForward") {
      assert(snap.findQuery.length > 0, "find-selected-sets-query", "query stayed empty");
      if (snap.matches > 0) {
        assert(snap.selectedText === snap.findQuery, "find-selected-selects-match", `selected=${snap.selectedText} query=${snap.findQuery}`);
        if (w.state.selectedFirst) {
          const expected = snap.matches > 1 ? 1 : 0;
          assert(snap.activeIndex === expected, "find-selected-forward-picks-next", `active=${snap.activeIndex} expected=${expected} matches=${snap.matches}`);
        } else {
          assert(snap.activeIndex >= 0 && snap.activeIndex < snap.matches, "find-selected-forward-in-range", `active=${snap.activeIndex} matches=${snap.matches}`);
        }
      } else {
        assert(snap.activeIndex === -1, "find-selected-no-match-clears-active", `active=${snap.activeIndex}`);
      }
    } else if (action.op === "openIncrementalBackward" || action.op === "openIncrementalForward") {
      assert(snap.isIncrementalSearchActive, "incremental-stays-active", "incremental search closed unexpectedly");
      if (action.query !== undefined) {
        assert(snap.findQuery === action.query, "incremental-query-set", `query=${snap.findQuery}`);
      }
      if (wasIncremental && action.query === undefined && action.op === "openIncrementalBackward") {
        if (prevMatches > 1) {
          const expected = (prevActive - 1 + prevMatches) % prevMatches;
          assert(snap.activeIndex === expected, "incremental-backward-advances", `active=${snap.activeIndex} expected=${expected} matches=${prevMatches}`);
        } else if (prevMatches === 1) {
          assert(snap.activeIndex === 0, "incremental-backward-single-stays", `active=${snap.activeIndex}`);
        } else {
          assert(snap.activeIndex === -1, "incremental-backward-no-match", `active=${snap.activeIndex}`);
        }
      } else if (wasIncremental && action.query === undefined && action.op === "openIncrementalForward") {
        if (prevMatches > 0) {
          const expected = (prevActive + 1) % prevMatches;
          assert(snap.activeIndex === expected, "incremental-forward-advances", `active=${snap.activeIndex} expected=${expected} matches=${prevMatches}`);
        } else {
          assert(snap.activeIndex === -1, "incremental-forward-no-match", `active=${snap.activeIndex}`);
        }
      } else if (action.query === "alpha") {
        if (snap.matches > 0) {
          assert(snap.selectedText === "alpha", "incremental-selects-match", `selected=${JSON.stringify(snap.selectedText)}`);
          assert(snap.activeIndex >= 0 && snap.activeIndex < snap.matches, "incremental-active-in-range", `active=${snap.activeIndex} matches=${snap.matches}`);
        } else {
          assert(snap.activeIndex === -1, "incremental-no-match-clears-active", `active=${snap.activeIndex}`);
        }
      }
    } else if (action.op === "acceptIncremental") {
      if (!wasIncremental) {
        assert(snap.accepted === false, "accept-without-incremental-fails", "AcceptIncrementalSearch succeeded without active incremental search");
      } else {
        assert(snap.accepted === (prevMatches > 0), "accept-incremental-result", `accepted=${snap.accepted} matches=${prevMatches}`);
        assert(snap.isIncrementalSearchActive === false, "accept-incremental-closes-box", "incremental search stayed active");
        assert(snap.isFindVisible === false, "accept-incremental-hides-find", "find bar stayed visible");
      }
    } else if (action.op === "cancelIncremental") {
      assert(snap.isIncrementalSearchActive === false, "cancel-incremental-closes-box", "incremental search stayed active");
      if (wasIncremental) {
        assert(snap.matches === 0 && snap.activeIndex === -1, "cancel-incremental-clears-matches", `matches=${snap.matches} active=${snap.activeIndex}`);
        assert(snap.isFindVisible === false, "cancel-incremental-hides-find", "find bar stayed visible");
      }
    }

    w.state.text = snap.text;
    w.state.canUndo = snap.canUndo;
    w.state.canRedo = snap.canRedo;
    w.state.activeIndex = snap.activeIndex;
    w.state.matches = snap.matches;
    w.state.incremental = snap.isIncrementalSearchActive;
    w.state.selectedFirst = action.op === "selectFirst";
    w.state.caretLine = snap.caretLine;
    w.state.caretColumn = snap.caretColumn;
  },
  check(w) {
    const snap = w.snapshots.doc;
    assert(snap.text === w.state.text, "text-matches-oracle", `snapshot text ${JSON.stringify(snap.text)} != oracle ${JSON.stringify(w.state.text)}`);
    assert(snap.originalText === INITIAL, "original-text-stays-initial", `original=${JSON.stringify(snap.originalText)}`);
    assert(snap.modified === (snap.text !== INITIAL), "modified-iff-text-differs", `modified=${snap.modified} text=${JSON.stringify(snap.text)}`);
    assert(snap.tabTitle === (snap.modified ? "tear.cs *" : "tear.cs"), "tab-title-tracks-modified", `title=${snap.tabTitle}`);
    if (snap.matches === 0)
      assert(snap.activeIndex === -1, "no-matches-clears-active", `active=${snap.activeIndex}`);
    else
      assert(snap.activeIndex >= -1 && snap.activeIndex < snap.matches, "active-index-in-range", `active=${snap.activeIndex} matches=${snap.matches}`);
    assert(snap.isIncrementalSearchActive === w.state.incremental, "incremental-matches-oracle", `active=${snap.isIncrementalSearchActive} expected=${w.state.incremental}`);
    w.collect(snap.modified ? "modified" : "clean");
  },
});
