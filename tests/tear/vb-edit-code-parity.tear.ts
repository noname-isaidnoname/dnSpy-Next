import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

type Act =
  | { op: "reset" }
  | { op: "openMethod" }
  | { op: "openAddClass" }
  | { op: "setVbProfile" }
  | { op: "setRelaxed" }
  | { op: "setStrictCode" }
  | { op: "compile" };

type OptionsSnap = {
  preprocessorSymbols: string;
  optimize: boolean;
  optionExplicit: boolean;
  optionInfer: boolean;
  optionStrict: boolean;
  optionCompareBinary: boolean;
  embedVbCoreRuntime: boolean;
};

type DiagSnap = {
  id: string;
  severity: string;
  isError: boolean;
};

type EditorSnap = {
  title: string;
  badge: string;
  isVisualBasic: boolean;
  code: string;
  mainText: string;
  contextText: string;
  documentNames: string[];
  contextPresent: boolean;
  targetLine: number;
  editorFontFamily: string;
  editorFontSize: number;
  showLineNumbers: boolean;
  wordWrap: boolean;
  tabSize: number;
  indentationSize: number;
  showSpaces: boolean;
  braceMatching: boolean;
  controlShowLineNumbers?: boolean;
  controlTabSize?: number;
  controlShowSpaces?: boolean;
  controlWordWrap?: boolean;
  options: OptionsSnap;
  diagnostics: DiagSnap[];
  status: string;
};

type Snap = {
  ok: boolean;
  windowOpen: boolean;
  settingsOptions: OptionsSnap;
  editor: EditorSnap | null;
  lastCompileOk: boolean;
  compiledType: string | null;
  typeExists: boolean;
};

interface State {
  strictCode: boolean;
  strictOn: boolean;
}

const vbe = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "vbeReset" });
    if (!reply.ok) throw new Error("vbe reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    const h = app.harness;
    let reply: any;
    switch (action.op) {
      case "reset":
        reply = await h.request({ op: "vbeReset" });
        break;
      case "openMethod":
        reply = await h.request({ op: "vbeOpenMethod" });
        break;
      case "openAddClass":
        reply = await h.request({ op: "vbeOpenAddClass", namespace: "DnSpy.SampleLibrary" });
        break;
      case "setVbProfile":
        reply = await h.request({
          op: "vbeSet",
          fields: {
            ShowTokenAndRvaComments: false,
            EditorFontFamily: "DejaVu Sans Mono",
            FontSize: 13,
            CodeEditorShowLineNumbers: true,
            CodeEditorTabSize: 4,
            CodeEditorWordWrap: true,
            CodeEditorVbFontFamily: "DejaVu Serif",
            CodeEditorVbFontSize: 19,
            CodeEditorVbShowLineNumbers: false,
            CodeEditorVbWordWrap: false,
            CodeEditorVbTabSize: 9,
            CodeEditorVbIndentationSize: 3,
            CodeEditorVbShowSpaces: true,
            CodeEditorVbBraceMatching: false,
            CodeEditorVbForceClearTypeIfNeeded: true,
            VisualBasicCompilerPreprocessorSymbols: "VB_FEATURE",
            VisualBasicCompilerOptimize: false,
            VisualBasicCompilerOptionStrict: true,
            VisualBasicCompilerOptionCompareBinary: false,
            VisualBasicCompilerOptionExplicit: true,
            VisualBasicCompilerOptionInfer: true,
          },
        });
        break;
      case "setRelaxed":
        reply = await h.request({
          op: "vbeSet",
          fields: {
            CodeEditorVbTabSize: 11,
            CodeEditorVbShowLineNumbers: true,
            VisualBasicCompilerPreprocessorSymbols: "VB_FEATURE;EXTRA",
            VisualBasicCompilerOptimize: true,
            VisualBasicCompilerOptionStrict: false,
          },
        });
        break;
      case "setStrictCode": {
        const opened = await h.request({ op: "vbeOpenAddClass", namespace: "DnSpy.SampleLibrary" });
        if (!opened.ok) throw new Error("open add class failed: " + JSON.stringify(opened));
        const strictReply = await h.request({ op: "vbeSet", fields: { VisualBasicCompilerPreprocessorSymbols: "VB_FEATURE", VisualBasicCompilerOptionStrict: true } });
        if (!strictReply.ok) throw new Error("set strict options failed: " + JSON.stringify(strictReply));
        const className = String(opened.compiledType).split(".").pop();
        const text =
          "Namespace DnSpy.SampleLibrary\n" +
          "    Public Class " + className + "\n" +
          "        Public Function ToInt(o As Object) As Integer\n" +
          "#If VB_FEATURE Then\n" +
          "            Return o\n" +
          "#Else\n" +
          "            Return MissingVbName\n" +
          "#End If\n" +
          "        End Function\n" +
          "    End Class\n" +
          "End Namespace\n";
        reply = await h.request({ op: "vbeSetCode", text });
        break;
      }
      case "compile":
        reply = await h.request({ op: "vbeCompile" });
        break;
      default:
        throw new Error("unknown action");
    }
    if (!reply.ok) throw new Error("vbe action failed: " + JSON.stringify(action) + " -> " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "vbeSnapshot" })) as Snap,
});

export default test<Act, State, { vbe: typeof vbe }>({
  id: "vb-edit-code-parity",
  maxSteps: 10,
  hosts: { vbe },
  state: () => ({ strictCode: false, strictOn: false }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "openMethod" }, 2),
      choice<Act>({ op: "openAddClass" }, 1),
      choice<Act>({ op: "setVbProfile" }, 3),
      choice<Act>({ op: "setRelaxed" }, 2),
      choice<Act>({ op: "setStrictCode" }, 2),
      choice<Act>({ op: "compile" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.vbe.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assert(snap.ok === true, "snapshot-ok");
    if (action.op === "reset") {
      w.state.strictCode = false;
      w.state.strictOn = false;
      assert(snap.windowOpen === true, "reset-window-open");
      assert(snap.editor !== null, "reset-editor-present");
      assert(snap.editor!.badge === "VB", "reset-badge-vb", String(snap.editor!.badge));
      assert(snap.editor!.isVisualBasic === true, "reset-is-vb");
      assert(snap.editor!.mainText.includes("IsOverdue"), "reset-main-is-overdue");
      assert(!snap.editor!.mainText.includes("ToString"), "reset-main-partial");
      assert(snap.editor!.contextText.includes("ToString"), "reset-context-has-tostring");
    } else if (action.op === "openMethod") {
      w.state.strictCode = false;
      assert(snap.windowOpen === true, "open-method-window-open");
      assert(snap.editor !== null, "open-method-editor-present");
      assert(snap.editor!.badge === "VB", "open-method-badge-vb", String(snap.editor!.badge));
      assert(snap.editor!.documentNames.includes("main.vb"), "open-method-main-name", JSON.stringify(snap.editor!.documentNames));
      assert(snap.editor!.documentNames.includes("main.g.vb"), "open-method-context-name", JSON.stringify(snap.editor!.documentNames));
      assert(snap.editor!.contextPresent === true, "open-method-context-present");
      assert(snap.editor!.mainText.includes("IsOverdue"), "open-method-main-is-overdue");
      assert(!snap.editor!.mainText.includes("ToString"), "open-method-main-partial");
      assert(snap.editor!.contextText.includes("ToString"), "open-method-context-has-tostring");
      assert(!snap.editor!.contextText.includes("IsOverdue"), "open-method-context-removed-member");
      const lines = snap.editor!.mainText.split(/\r?\n/);
      assert(lines[snap.editor!.targetLine - 1]?.includes("IsOverdue") === true, "open-method-target-line", String(snap.editor!.targetLine));
    } else if (action.op === "openAddClass") {
      w.state.strictCode = false;
      assert(snap.windowOpen === true, "open-add-window-open");
      assert(snap.editor !== null, "open-add-editor-present");
      assert(snap.editor!.badge === "VB", "open-add-badge-vb", String(snap.editor!.badge));
      const className = String(snap.compiledType).split(".").pop();
      assert(snap.editor!.code.includes("Class " + className), "open-add-class-code", snap.editor!.code);
      assert(snap.editor!.documentNames.length === 1 && snap.editor!.documentNames[0] === "main.vb", "open-add-doc-name", JSON.stringify(snap.editor!.documentNames));
    } else if (action.op === "setVbProfile") {
      w.state.strictOn = true;
      assert(snap.settingsOptions.preprocessorSymbols === "VB_FEATURE", "vb-profile-symbol", snap.settingsOptions.preprocessorSymbols);
      assert(snap.settingsOptions.optimize === false, "vb-profile-optimize");
      assert(snap.settingsOptions.optionStrict === true, "vb-profile-strict");
      assert(snap.settingsOptions.optionCompareBinary === false, "vb-profile-compare");
      if (snap.windowOpen && snap.editor !== null) {
        const e = snap.editor;
        assert(e.options.preprocessorSymbols === "VB_FEATURE", "vb-profile-editor-symbol", e.options.preprocessorSymbols);
        assert(e.options.optionStrict === true, "vb-profile-editor-strict");
        assert(e.options.optimize === false, "vb-profile-editor-optimize");
        assert(e.editorFontFamily === "DejaVu Serif", "vb-profile-font-family", e.editorFontFamily);
        assert(e.editorFontSize === 19, "vb-profile-font-size", String(e.editorFontSize));
        assert(e.showLineNumbers === false, "vb-profile-line-numbers", String(e.showLineNumbers));
        assert(e.wordWrap === false, "vb-profile-word-wrap", String(e.wordWrap));
        assert(e.tabSize === 9, "vb-profile-tab-size", String(e.tabSize));
        assert(e.indentationSize === 3, "vb-profile-indent", String(e.indentationSize));
        assert(e.showSpaces === true, "vb-profile-show-spaces");
        assert(e.braceMatching === false, "vb-profile-brace-matching");
        assert(e.controlShowLineNumbers === false, "vb-profile-control-line-numbers", String(e.controlShowLineNumbers));
        assert(e.controlTabSize === 9, "vb-profile-control-tab", String(e.controlTabSize));
        assert(e.controlShowSpaces === true, "vb-profile-control-spaces");
        assert(e.controlWordWrap === false, "vb-profile-control-wrap");
      }
    } else if (action.op === "setRelaxed") {
      w.state.strictOn = false;
      assert(snap.settingsOptions.preprocessorSymbols === "VB_FEATURE;EXTRA", "relaxed-symbol", snap.settingsOptions.preprocessorSymbols);
      assert(snap.settingsOptions.optimize === true, "relaxed-optimize");
      assert(snap.settingsOptions.optionStrict === false, "relaxed-strict");
      if (snap.windowOpen && snap.editor !== null) {
        const e = snap.editor;
        assert(e.options.preprocessorSymbols === "VB_FEATURE;EXTRA", "relaxed-editor-symbol", e.options.preprocessorSymbols);
        assert(e.options.optimize === true, "relaxed-editor-optimize");
        assert(e.options.optionStrict === false, "relaxed-editor-strict");
        assert(e.tabSize === 11, "relaxed-tab-size", String(e.tabSize));
        assert(e.showLineNumbers === true, "relaxed-line-numbers");
        assert(e.controlTabSize === 11, "relaxed-control-tab", String(e.controlTabSize));
        assert(e.controlShowLineNumbers === true, "relaxed-control-line-numbers");
      }
    } else if (action.op === "setStrictCode") {
      w.state.strictCode = true;
      w.state.strictOn = true;
      assert(snap.windowOpen === true, "strict-code-window-open");
      assert(snap.settingsOptions.optionStrict === true, "strict-code-option-strict");
      assert(snap.settingsOptions.preprocessorSymbols === "VB_FEATURE", "strict-code-symbol", snap.settingsOptions.preprocessorSymbols);
      assert(snap.editor !== null, "strict-code-editor-present");
      assert(snap.editor!.badge === "VB", "strict-code-badge-vb");
      assert(snap.editor!.code.includes("#If VB_FEATURE Then"), "strict-code-has-symbol", snap.editor!.code);
      assert(snap.editor!.code.includes("Return o"), "strict-code-has-return-o", snap.editor!.code);
    } else if (action.op === "compile") {
      if (w.state.strictCode && w.state.strictOn) {
        assert(snap.lastCompileOk === false, "compile-strict-code-must-fail");
        assert(snap.windowOpen === true, "compile-strict-keeps-window");
        assert(snap.editor !== null, "compile-strict-editor-present");
        assert(snap.editor!.diagnostics.some(d => d.id === "BC30512"), "compile-strict-diagnostic", JSON.stringify(snap.editor!.diagnostics));
      } else {
        assert(snap.lastCompileOk === true, "compile-expected-success", JSON.stringify(snap.editor?.diagnostics ?? []));
        assert(snap.windowOpen === false, "compile-success-closes-window");
        assert(snap.typeExists === true, "compile-success-adds-type", String(snap.compiledType));
      }
    }
  },
  check(w) {
    const snap = w.snapshots.vbe;
    assert(snap.ok === true, "final-snapshot-ok");
    if (snap.windowOpen) {
      assert(snap.editor !== null, "final-editor-present");
      assert(snap.editor!.badge === "VB", "final-badge-vb", String(snap.editor!.badge));
      assert(snap.editor!.isVisualBasic === true, "final-is-vb");
      assert(snap.editor!.options.preprocessorSymbols === snap.settingsOptions.preprocessorSymbols, "final-options-symbol-match", snap.editor!.options.preprocessorSymbols + " vs " + snap.settingsOptions.preprocessorSymbols);
      assert(snap.editor!.options.optionStrict === snap.settingsOptions.optionStrict, "final-options-strict-match");
      assert(snap.editor!.options.optimize === snap.settingsOptions.optimize, "final-options-optimize-match");
    } else {
      assert(snap.editor === null, "final-closed-no-editor");
    }
  },
});
