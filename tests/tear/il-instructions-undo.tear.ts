import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: IlInstructionsViewModel / IlMethodBodyModel undo-redo state for a method
// whose locals use compiler-generated nested types (driven through tests/DnSpy.App.TearHost).
type Act = { op: "addNop" } | { op: "undo" } | { op: "redo" };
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
    if (action.op === "addNop") reply = await app.harness.request({ op: "ilAddNop" });
    else if (action.op === "undo") reply = await app.harness.request({ op: "ilUndo" });
    else reply = await app.harness.request({ op: "ilRedo" });
    if (!reply.ok) throw new Error("harness action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "ilSnapshot" })) as Snap,
});

export default test<Act, never, { il: typeof il }>({
  id: "il-instructions-undo-validation",
  maxSteps: 8,
  hosts: { il },
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "addNop" }, 2),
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
    if (action.op === "undo" || action.op === "redo") {
      assert(snap.hasErrors === false, "undo-redo-keeps-body-valid", `after ${action.op} hasErrors=${snap.hasErrors}: ${snap.errorSummary}`);
      assert(snap.canApply, "undo-redo-keeps-apply-enabled", `after ${action.op} canApply=false: ${snap.errorSummary}`);
    }
  },
  check(w) {
    const snap = w.snapshots.il;
    assert(snap.hasErrors === false, "body-valid-after-step", `hasErrors=${snap.hasErrors}: ${snap.errorSummary}`);
    w.collect(snap.hasErrors ? "invalid" : "valid");
  },
});
