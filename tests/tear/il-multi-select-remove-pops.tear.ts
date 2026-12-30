import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: IlInstructionsViewModel multi-selection + RemoveInstructionAndAddPops
// command state (driven through tests/DnSpy.App.TearHost).
type Act = { op: "selectCalls" } | { op: "removePops" } | { op: "undo" } | { op: "redo" };
type Snap = {
  ok: boolean;
  methodToken: number;
  methodSignature: string;
  hasErrors: boolean;
  errorSummary: string;
  canUndo: boolean;
  canRedo: boolean;
  canApply: boolean;
  instructionCount: number;
  selectedCount: number;
  callCount: number;
  canRemoveAddPops: boolean;
  statusText: string;
  localTypes: string[];
  issues: string[];
};

const il = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "ilReset" });
    if (!reply.ok) throw new Error("il reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "selectCalls") reply = await app.harness.request({ op: "ilSelectCalls", count: 2 });
    else if (action.op === "removePops") reply = await app.harness.request({ op: "ilRemoveAddPops" });
    else if (action.op === "undo") reply = await app.harness.request({ op: "ilUndo" });
    else reply = await app.harness.request({ op: "ilRedo" });
    if (!reply.ok) throw new Error("harness action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "ilSnapshot" })) as Snap,
});

export default test<Act, never, { il: typeof il }>({
  id: "il-multi-select-remove-add-pops",
  maxSteps: 9,
  hosts: { il },
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "selectCalls" }, 1),
      choice<Act>({ op: "removePops" }, 2),
      choice<Act>({ op: "undo" }, 2),
      choice<Act>({ op: "redo" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.il.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "removePops") {
      if (snap.canUndo) {
        assert(snap.hasErrors === false, "remove-pops-keeps-body-valid", `hasErrors=${snap.hasErrors}: ${snap.errorSummary}`);
        assert(snap.statusText.includes("Removed"), "remove-pops-sets-status", `statusText=${snap.statusText}`);
      } else {
        assert(snap.selectedCount === 0, "remove-pops-noop-requires-no-selection", `selectedCount=${snap.selectedCount}`);
      }
    } else if (action.op === "selectCalls") {
      assert(snap.selectedCount <= 2, "multi-select-bounded", `selectedCount=${snap.selectedCount}`);
      if (snap.selectedCount > 0)
        assert(snap.canRemoveAddPops, "multi-select-enables-remove-pops", "canRemoveAddPops=false with selection");
      else
        assert(!snap.canRemoveAddPops, "empty-selection-disables-remove-pops", "canRemoveAddPops=true without selection");
    } else {
      assert(snap.hasErrors === false, "undo-redo-keeps-body-valid", `after ${action.op} hasErrors=${snap.hasErrors}: ${snap.errorSummary}`);
      assert(snap.canApply, "undo-redo-keeps-apply-enabled", `after ${action.op} canApply=false: ${snap.errorSummary}`);
    }
  },
  check(w) {
    const snap = w.snapshots.il;
    assert(snap.hasErrors === false, "body-valid-after-step", `hasErrors=${snap.hasErrors}: ${snap.errorSummary}`);
    assert(snap.canApply, "apply-enabled-after-step", `canApply=false: ${snap.errorSummary}`);
    if (snap.selectedCount === 0)
      assert(!snap.canRemoveAddPops, "no-selection-no-remove-pops", "canRemoveAddPops=true with selectedCount=0");
    w.collect(snap.hasErrors ? "invalid" : "valid");
  },
});
