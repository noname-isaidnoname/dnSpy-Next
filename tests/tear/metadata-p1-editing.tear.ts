import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: MetadataEditorViewModel method editing state (parameter order moves,
// generic calling-convention validation, apply -> edit-mode transition) via tests/DnSpy.App.TearHost.
type Act =
  | { op: "addParam" }
  | { op: "moveSecondUp" }
  | { op: "badCount" }
  | { op: "validCount" }
  | { op: "apply" };
type Snap = {
  ok: boolean;
  name: string;
  mode: string;
  canSave: boolean;
  hasError: boolean;
  error: string;
  paramCount: number;
  paramOrder: string[];
  genericParamCount: number;
  genericCountText: string;
  lastApplySuccess: boolean;
  lastApplyError: string;
  methodExists: boolean;
  methodGenericCount: number;
  hasBoardNode: boolean;
};

const meta = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "metaReset" });
    if (!reply.ok) throw new Error("meta reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "addParam") reply = await app.harness.request({ op: "metaAddParam" });
    else if (action.op === "moveSecondUp") reply = await app.harness.request({ op: "metaMoveSecondUp" });
    else if (action.op === "badCount") reply = await app.harness.request({ op: "metaSetBadGenericCount" });
    else if (action.op === "validCount") reply = await app.harness.request({ op: "metaSetValidGenericCount" });
    else reply = await app.harness.request({ op: "metaApply" });
    if (!reply.ok) throw new Error("harness action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "metaSnapshot" })) as Snap,
});

export default test<Act, never, { meta: typeof meta }>({
  id: "metadata-p1-editing",
  maxSteps: 8,
  hosts: { meta },
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "addParam" }, 2),
      choice<Act>({ op: "moveSecondUp" }, 2),
      choice<Act>({ op: "badCount" }, 1),
      choice<Act>({ op: "validCount" }, 2),
      choice<Act>({ op: "apply" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.meta.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "badCount") {
      assert(snap.hasError, "bad-generic-count-invalid", "bad count did not produce an error");
      assert(!snap.canSave, "bad-generic-count-blocks-save", "canSave=true with bad count");
    } else if (action.op === "validCount") {
      assert(!snap.hasError, "valid-generic-count-accepted", `still invalid: ${snap.error}`);
      assert(snap.canSave, "valid-generic-count-allows-save", "canSave=false with valid count");
    } else if (action.op === "apply") {
      if (!snap.hasError)
        assert(snap.lastApplySuccess, "apply-succeeds-when-valid", `apply failed: ${snap.lastApplyError}`);
      else
        assert(!snap.lastApplySuccess, "apply-fails-when-invalid", "lastApplySuccess=true with validation error");
      if (snap.lastApplySuccess) {
        assert(snap.methodExists, "apply-creates-method", "lastApplySuccess without method");
        assert(snap.mode === "EditMethod", "apply-switches-to-edit-mode", `mode=${snap.mode}`);
      }
    } else if (action.op === "moveSecondUp") {
      assert(snap.paramOrder.length === snap.paramCount, "move-keeps-param-count", "paramOrder/paramCount mismatch");
      assert(snap.canSave === !snap.hasError, "move-updates-validation", "canSave/hasError mismatch");
    } else if (action.op === "addParam") {
      assert(snap.paramCount <= 3, "add-param-bounded", `paramCount=${snap.paramCount}`);
    }
  },
  check(w) {
    const snap = w.snapshots.meta;
    assert(snap.canSave === !snap.hasError, "save-enabled-iff-valid", `canSave=${snap.canSave} hasError=${snap.hasError}`);
    assert(snap.paramOrder.length === snap.paramCount, "param-order-matches-count", "paramOrder/paramCount mismatch");
    assert(snap.paramCount >= 1 && snap.paramCount <= 3, "param-count-range", `paramCount=${snap.paramCount}`);
    if (snap.lastApplySuccess) {
      assert(snap.methodExists, "applied-method-exists", "lastApplySuccess=true but method missing");
      assert(snap.methodGenericCount === 1, "applied-method-generic-count", `methodGenericCount=${snap.methodGenericCount}`);
    }
    w.collect(snap.hasError ? "invalid" : "valid");
  },
});
