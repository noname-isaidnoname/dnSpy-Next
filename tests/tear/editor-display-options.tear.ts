import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

type Act =
  | { op: "reset" }
  | { op: "setOutput"; field: string; value: any }
  | { op: "setCurrent"; index: number }
  | { op: "setRepl"; field: string; value: any };

type ControlSnap = {
  text: string;
  referenceWord: string;
  relatedKeyword: string;
  highlightRanges: number;
  detectedUrls: number;
  showBlockStructure: boolean;
  blockStructureLineKind: number;
  indentationSize: number;
  wordWrapVisualGlyphs: boolean;
  compressed: boolean;
};
type Snap = {
  ok: boolean;
  output: {
    highlightReferences: boolean;
    highlightRelatedKeywords: boolean;
    braceMatching: boolean;
    displayUrlsAsHyperlinks: boolean;
    showBlockStructure: boolean;
    blockStructureLineKind: number;
    indentationSize: number;
    wordWrap: boolean;
    wordWrapVisualGlyphs: boolean;
    forceClearTypeIfNeeded: boolean;
    cutOrCopyBlankLineIfNoSelection: boolean;
    currentEntryMessage: string;
    forceClearTypeMode: string;
    controls: ControlSnap[];
  };
  repl: {
    forceClearTypeIfNeeded: boolean;
    cutOrCopyBlankLineIfNoSelection: boolean;
    wordWrapVisualGlyphs: boolean;
    forceClearTypeMode: string;
    hasView: boolean;
  };
};
interface State {
  currentMessage: string;
}

const messages = ["alpha beta", "alpha gamma", "yield return", "call(x)", "see https://example.com/docs", "\tindented", ""];

const ui = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "editorUiReset" });
    if (!reply.ok) throw new Error("editor ui reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    const h = app.harness;
    let reply: any;
    if (action.op === "reset") reply = await h.request({ op: "editorUiReset" });
    else if (action.op === "setOutput") reply = await h.request({ op: "editorUiSet", target: "output", field: action.field, value: action.value });
    else if (action.op === "setCurrent") reply = await h.request({ op: "editorUiSet", target: "output", field: "currentEntry", value: action.index });
    else reply = await h.request({ op: "editorUiSet", target: "repl", field: action.field, value: action.value });
    if (!reply.ok) throw new Error("editor ui action failed: " + JSON.stringify(action) + " -> " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "editorUiSnapshot" })) as Snap,
});

function control(snap: Snap, text: string): ControlSnap {
  const found = snap.output.controls.find(c => c.text === text || (text === "" && c.text === ""));
  if (!found) throw new Error("control missing for " + JSON.stringify(text) + " in " + JSON.stringify(snap.output.controls.map(c => c.text)));
  return found;
}
function indentedControl(snap: Snap): ControlSnap {
  const found = snap.output.controls.find(c => c.text.endsWith("indented"));
  if (!found) throw new Error("indented control missing");
  return found;
}

export default test<Act, State, { ui: typeof ui }>({
  id: "editor-display-options",
  maxSteps: 14,
  hosts: { ui },
  state: () => ({ currentMessage: "alpha beta" }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "setOutput", field: "highlightReferences", value: false }, 2),
      choice<Act>({ op: "setOutput", field: "highlightReferences", value: true }, 2),
      choice<Act>({ op: "setCurrent", index: 2 }, 2),
      choice<Act>({ op: "setCurrent", index: 0 }, 1),
      choice<Act>({ op: "setOutput", field: "highlightRelatedKeywords", value: true }, 2),
      choice<Act>({ op: "setOutput", field: "highlightRelatedKeywords", value: false }, 2),
      choice<Act>({ op: "setOutput", field: "braceMatching", value: false }, 2),
      choice<Act>({ op: "setOutput", field: "braceMatching", value: true }, 1),
      choice<Act>({ op: "setOutput", field: "displayUrlsAsHyperlinks", value: false }, 2),
      choice<Act>({ op: "setOutput", field: "displayUrlsAsHyperlinks", value: true }, 1),
      choice<Act>({ op: "setOutput", field: "showBlockStructure", value: false }, 1),
      choice<Act>({ op: "setOutput", field: "showBlockStructure", value: true }, 1),
      choice<Act>({ op: "setOutput", field: "blockStructureLineKind", value: 1 }, 1),
      choice<Act>({ op: "setOutput", field: "indentationSize", value: 8 }, 1),
      choice<Act>({ op: "setOutput", field: "wordWrapVisualGlyphs", value: false }, 1),
      choice<Act>({ op: "setOutput", field: "forceClearTypeIfNeeded", value: true }, 2),
      choice<Act>({ op: "setOutput", field: "forceClearTypeIfNeeded", value: false }, 1),
      choice<Act>({ op: "setOutput", field: "cutOrCopyBlankLineIfNoSelection", value: false }, 1),
      choice<Act>({ op: "setRepl", field: "forceClearTypeIfNeeded", value: true }, 2),
      choice<Act>({ op: "setRepl", field: "wordWrapVisualGlyphs", value: false }, 1),
      choice<Act>({ op: "setRepl", field: "cutOrCopyBlankLineIfNoSelection", value: false }, 1),
    ];
  },
  act(w, action) {
    w.hosts.ui.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assert(snap.ok === true, "snapshot-ok");
    assert(snap.output.controls.length >= 7, "output-controls-rendered", String(snap.output.controls.length));
    if (action.op === "reset") {
      w.state.currentMessage = "alpha beta";
      assert(snap.output.currentEntryMessage === "alpha beta", "reset-current-entry", snap.output.currentEntryMessage);
      assert(snap.output.forceClearTypeMode === "Unspecified", "reset-force-cleartype", snap.output.forceClearTypeMode);
    } else if (action.op === "setCurrent") {
      w.state.currentMessage = messages[action.index];
      assert(snap.output.currentEntryMessage === w.state.currentMessage, "set-current-entry", snap.output.currentEntryMessage);
    } else if (action.op === "setOutput") {
      if (action.field === "highlightReferences") {
        assert(snap.output.highlightReferences === action.value, "output-highlight-references", String(snap.output.highlightReferences));
        if (!action.value)
          assert(snap.output.controls.every(c => c.referenceWord === ""), "no-reference-words-when-off", JSON.stringify(snap.output.controls));
        else
          assert(snap.output.controls.some(c => c.referenceWord !== ""), "reference-words-when-on", JSON.stringify(snap.output.controls));
      } else if (action.field === "highlightRelatedKeywords") {
        assert(snap.output.highlightRelatedKeywords === action.value, "output-highlight-related", String(snap.output.highlightRelatedKeywords));
        if (!action.value)
          assert(snap.output.controls.every(c => c.relatedKeyword === ""), "no-related-keywords-when-off", JSON.stringify(snap.output.controls));
        else if (w.state.currentMessage.includes("yield") || w.state.currentMessage.includes("return"))
          assert(snap.output.controls.some(c => c.relatedKeyword !== "" && c.highlightRanges > 0), "related-keyword-ranges-when-on", JSON.stringify(snap.output.controls));
      } else if (action.field === "braceMatching") {
        assert(snap.output.braceMatching === action.value, "output-brace-matching", String(snap.output.braceMatching));
        const brace = control(snap, "call(x)");
        assert(action.value ? brace.highlightRanges >= 2 : brace.highlightRanges === 0, "brace-highlight-ranges", JSON.stringify(brace));
      } else if (action.field === "displayUrlsAsHyperlinks") {
        assert(snap.output.displayUrlsAsHyperlinks === action.value, "output-urls", String(snap.output.displayUrlsAsHyperlinks));
        const url = control(snap, "see https://example.com/docs");
        assert(url.detectedUrls === (action.value ? 1 : 0), "url-detection", JSON.stringify(url));
      } else if (action.field === "showBlockStructure") {
        assert(snap.output.showBlockStructure === action.value, "output-block-structure", String(snap.output.showBlockStructure));
        assert(indentedControl(snap).showBlockStructure === action.value, "control-block-structure", JSON.stringify(indentedControl(snap)));
      } else if (action.field === "blockStructureLineKind") {
        assert(snap.output.blockStructureLineKind === action.value, "output-block-kind", String(snap.output.blockStructureLineKind));
        assert(indentedControl(snap).blockStructureLineKind === action.value, "control-block-kind", JSON.stringify(indentedControl(snap)));
      } else if (action.field === "indentationSize") {
        assert(snap.output.indentationSize === action.value, "output-indent", String(snap.output.indentationSize));
        assert(indentedControl(snap).indentationSize === action.value, "control-indent", JSON.stringify(indentedControl(snap)));
      } else if (action.field === "wordWrapVisualGlyphs") {
        assert(snap.output.wordWrapVisualGlyphs === action.value, "output-wrap-glyphs", String(snap.output.wordWrapVisualGlyphs));
        assert(indentedControl(snap).wordWrapVisualGlyphs === action.value, "control-wrap-glyphs", JSON.stringify(indentedControl(snap)));
      } else if (action.field === "forceClearTypeIfNeeded") {
        assert(snap.output.forceClearTypeIfNeeded === action.value, "output-cleartype", String(snap.output.forceClearTypeIfNeeded));
        assert(snap.output.forceClearTypeMode === (action.value ? "SubpixelAntialias" : "Unspecified"), "output-cleartype-mode", snap.output.forceClearTypeMode);
      } else if (action.field === "cutOrCopyBlankLineIfNoSelection") {
        assert(snap.output.cutOrCopyBlankLineIfNoSelection === action.value, "output-cut-blank", String(snap.output.cutOrCopyBlankLineIfNoSelection));
      }
      const blank = control(snap, "");
      assert(blank.compressed === true, "blank-line-compressed", JSON.stringify(blank));
    } else if (action.op === "setRepl") {
      if (action.field === "forceClearTypeIfNeeded") {
        assert(snap.repl.forceClearTypeIfNeeded === action.value, "repl-cleartype", String(snap.repl.forceClearTypeIfNeeded));
        assert(snap.repl.forceClearTypeMode === (action.value ? "SubpixelAntialias" : "Unspecified"), "repl-cleartype-mode", snap.repl.forceClearTypeMode);
      } else if (action.field === "wordWrapVisualGlyphs") {
        assert(snap.repl.wordWrapVisualGlyphs === action.value, "repl-wrap-glyphs", String(snap.repl.wordWrapVisualGlyphs));
      } else if (action.field === "cutOrCopyBlankLineIfNoSelection") {
        assert(snap.repl.cutOrCopyBlankLineIfNoSelection === action.value, "repl-cut-blank", String(snap.repl.cutOrCopyBlankLineIfNoSelection));
      }
    }
  },
  check(w) {
    const snap = w.snapshots.ui;
    assert(snap.ok === true, "settings-ok");
    assert(snap.output.currentEntryMessage === w.state.currentMessage, "current-entry-oracle", snap.output.currentEntryMessage);
    assert(snap.output.controls.every(c => c.highlightRanges >= 0 && c.detectedUrls >= 0), "ranges-non-negative");
    assert(snap.output.forceClearTypeMode === (snap.output.forceClearTypeIfNeeded ? "SubpixelAntialias" : "Unspecified"), "cleartype-mode-oracle", snap.output.forceClearTypeMode);
    assert(snap.repl.forceClearTypeMode === (snap.repl.forceClearTypeIfNeeded ? "SubpixelAntialias" : "Unspecified"), "repl-cleartype-oracle", snap.repl.forceClearTypeMode);
  },
});
