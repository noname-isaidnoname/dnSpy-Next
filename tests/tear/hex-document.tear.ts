import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: HexDocument from src/DnSpy.App/Controls/HexView.cs, driven through
// tests/DnSpy.App.TearHost. Tracks the last saved bytes only because HexDocument exposes IsDirty
// but not the saved snapshot it compares against.
const INITIAL_HEX = "01020304";

type Act =
  | { op: "set"; offset: number; value: number }
  | { op: "insert"; offset: number; hex: string }
  | { op: "delete"; offset: number; count: number }
  | { op: "undo" }
  | { op: "redo" }
  | { op: "save" };
type Snap = {
  ok: boolean;
  bytes: string;
  dirty: boolean;
  canUndo: boolean;
  canRedo: boolean;
  undoCount: number;
};
interface State {
  savedBytes: string;
}

const hex = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "hexReset", hex: INITIAL_HEX });
    if (!reply.ok) throw new Error("harness reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "set") {
      reply = await app.harness.request({ op: "hexSet", offset: action.offset, value: action.value });
    } else if (action.op === "insert") {
      reply = await app.harness.request({ op: "hexInsert", offset: action.offset, hex: action.hex });
    } else if (action.op === "delete") {
      reply = await app.harness.request({ op: "hexDelete", offset: action.offset, count: action.count });
    } else if (action.op === "undo") {
      reply = await app.harness.request({ op: "hexUndo" });
    } else if (action.op === "redo") {
      reply = await app.harness.request({ op: "hexRedo" });
    } else {
      reply = await app.harness.request({ op: "hexSave" });
    }
    if (!reply.ok) throw new Error("harness action failed: " + JSON.stringify(reply));
    return await app.harness.request({ op: "hexSnapshot" }) as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "hexSnapshot" })) as Snap,
});

export default test<Act, State, { hex: typeof hex }>({
  id: "hex-document-dirty",
  maxSteps: 10,
  hosts: { hex },
  state: () => ({ savedBytes: INITIAL_HEX }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "set", offset: 0, value: 0x11 }, 2),
      choice<Act>({ op: "set", offset: 1, value: 0x22 }, 2),
      choice<Act>({ op: "set", offset: 2, value: 0x33 }, 2),
      choice<Act>({ op: "insert", offset: 1, hex: "AA" }, 1),
      choice<Act>({ op: "delete", offset: 0, count: 1 }, 1),
      choice<Act>({ op: "undo" }, 2),
      choice<Act>({ op: "redo" }, 1),
      choice<Act>({ op: "save" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.hex.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    if (action.op === "save") {
      assert(snap.dirty === false, "save-clears-dirty", `MarkSaved left dirty=true for ${snap.bytes}`);
      w.state.savedBytes = snap.bytes;
    }
    assert(snap.canUndo === (snap.undoCount > 0), "can-undo-matches-count", `canUndo=${snap.canUndo} count=${snap.undoCount}`);
  },
  check(w) {
    const snap = w.snapshots.hex;
    const differsFromSaved = snap.bytes !== w.state.savedBytes;
    assert(
      snap.dirty === differsFromSaved,
      "dirty-iff-bytes-differ-from-saved",
      `dirty=${snap.dirty} but bytes=${snap.bytes} saved=${w.state.savedBytes} undoCount=${snap.undoCount}`,
    );
    w.collect(snap.dirty ? "dirty" : "clean");
  },
});
