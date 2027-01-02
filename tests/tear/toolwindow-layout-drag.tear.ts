import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: tool-window layout persistence (orientation, group sizes, active group/tab,
// independent left/right dock widths), cross-side group closing and tab drag/drop through the VM
// docking model and MainWindow chrome, driven through tests/DnSpy.App.TearHost.
type Side = "Left" | "Right" | "Top" | "Bottom";
type Act =
  | { op: "show"; id: string }
  | { op: "move"; id: string; side: Side }
  | { op: "newGroup"; orientation: "Horizontal" | "Vertical" }
  | { op: "setOrientation"; side: Side; orientation: "Horizontal" | "Vertical" }
  | { op: "setGroupSize"; id: string; size: number }
  | { op: "setSideSize"; side: Side; size: number }
  | { op: "dragTab"; sourceId: string; targetId: string }
  | { op: "closeAllGroupsButThis"; id: string }
  | { op: "saveReload" };
type SnapItem = { id: string; side: string; visible: boolean; active: boolean; groupIndex: number };
type SnapGroup = { side: string; order: number; active: boolean; activeId: string | null; size: number; items: string[] };
type Snap = {
  ok: boolean;
  items: SnapItem[];
  groups: SnapGroup[];
  orientations: Record<string, string>;
  sideSizes: Record<string, number>;
  activeId: string | null;
};
interface State {
  layoutSig: string;
}

function layoutSignature(snap: Snap): string {
  const groups = [...snap.groups]
    .sort((a, b) => (a.side + ":" + a.order).localeCompare(b.side + ":" + b.order))
    .map(g => `${g.side}:${g.order}:${g.size.toFixed(2)}:${g.items.join(",")}`);
  const hidden = snap.items.filter(i => !i.visible).map(i => `${i.id}:${i.side}`).sort();
  const orientations = Object.keys(snap.orientations).sort().map(k => `${k}:${snap.orientations[k]}`).join(",");
  const sideSizes = Object.keys(snap.sideSizes).sort().map(k => `${k}:${snap.sideSizes[k].toFixed(1)}`).join(",");
  return groups.join("|") + "||" + hidden.join(",") + "||" + orientations + "||" + sideSizes;
}

const shell = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "shellReset" });
    if (!reply.ok) throw new Error("shell reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "show") reply = await app.harness.request({ op: "shellShow", id: action.id });
    else if (action.op === "move") reply = await app.harness.request({ op: "shellMove", id: action.id, side: action.side });
    else if (action.op === "newGroup") reply = await app.harness.request({ op: "shellNewGroup", orientation: action.orientation });
    else if (action.op === "setOrientation") reply = await app.harness.request({ op: "shellSetOrientation", side: action.side, orientation: action.orientation });
    else if (action.op === "setGroupSize") reply = await app.harness.request({ op: "shellSetGroupSize", id: action.id, size: action.size });
    else if (action.op === "setSideSize") reply = await app.harness.request({ op: "shellSetSideSize", side: action.side, size: action.size });
    else if (action.op === "dragTab") reply = await app.harness.request({ op: "shellDragTab", sourceId: action.sourceId, targetId: action.targetId });
    else if (action.op === "closeAllGroupsButThis") reply = await app.harness.request({ op: "shellCloseAllGroupsButThis", id: action.id });
    else reply = await app.harness.request({ op: "shellSaveReload" });
    if (!reply.ok) throw new Error("shell action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "shellSnapshot" })) as Snap,
});

function assertInvariants(snap: Snap, tag: string) {
  const visible = snap.items.filter(i => i.visible);
  for (const item of snap.items) {
    if (item.visible) {
      assert(item.groupIndex >= 0 && item.groupIndex < snap.groups.length, "visible-" + tag + "-group-" + item.id, JSON.stringify(item));
      const group = snap.groups[item.groupIndex];
      assert(group.items.includes(item.id), "visible-" + tag + "-contains-" + item.id, JSON.stringify(group));
      assert(group.side === item.side, "visible-" + tag + "-side-" + item.id, group.side + " vs " + item.side);
    } else {
      assert(item.groupIndex === -1 && !item.active, "hidden-" + tag + "-clean-" + item.id, JSON.stringify(item));
    }
  }
  for (const group of snap.groups) {
    assert(group.items.length > 0, "group-" + tag + "-nonempty", JSON.stringify(group));
    assert(group.size > 0 && Number.isFinite(group.size), "group-" + tag + "-positive-size", JSON.stringify(group));
  }
  if (snap.activeId !== null) {
    const active = snap.items.find(i => i.id === snap.activeId);
    assert(active !== undefined && active.visible, "active-" + tag + "-visible", String(snap.activeId));
  }
}

export default test<Act, State, { shell: typeof shell }>({
  id: "toolwindow-layout-persist-drag",
  maxSteps: 10,
  hosts: { shell },
  state: () => ({ layoutSig: "" }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "show", id: "Bookmarks" }, 2),
      choice<Act>({ op: "move", id: "Bookmarks", side: "Right" }, 2),
      choice<Act>({ op: "move", id: "Output", side: "Top" }, 1),
      choice<Act>({ op: "newGroup", orientation: "Vertical" }, 3),
      choice<Act>({ op: "newGroup", orientation: "Horizontal" }, 1),
      choice<Act>({ op: "setOrientation", side: "Bottom", orientation: "Vertical" }, 3),
      choice<Act>({ op: "setOrientation", side: "Bottom", orientation: "Horizontal" }, 1),
      choice<Act>({ op: "setGroupSize", id: "Bookmarks", size: 2.5 }, 2),
      choice<Act>({ op: "setGroupSize", id: "Search", size: 0.75 }, 2),
      choice<Act>({ op: "setSideSize", side: "Left", size: 345 }, 2),
      choice<Act>({ op: "setSideSize", side: "Right", size: 215 }, 2),
      choice<Act>({ op: "setSideSize", side: "Bottom", size: 265 }, 1),
      choice<Act>({ op: "dragTab", sourceId: "Bookmarks", targetId: "Output" }, 3),
      choice<Act>({ op: "dragTab", sourceId: "Output", targetId: "Bookmarks" }, 2),
      choice<Act>({ op: "closeAllGroupsButThis", id: "Bookmarks" }, 1),
      choice<Act>({ op: "saveReload" }, 5),
    ];
  },
  act(w, action) {
    w.hosts.shell.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const previousSig = w.state.layoutSig;
    assertInvariants(snap, action.op);
    if (action.op === "setOrientation") {
      if (snap.groups.some(g => g.side === action.side)) {
        assert(snap.orientations[action.side] === action.orientation, "set-orientation-applied", JSON.stringify(snap.orientations));
      }
    } else if (action.op === "setSideSize") {
      assert(Math.abs(snap.sideSizes[action.side] - action.size) < 0.01, "set-side-size-applied", JSON.stringify(snap.sideSizes));
    } else if (action.op === "setGroupSize") {
      const item = snap.items.find(i => i.id === action.id);
      if (item && item.visible && item.groupIndex >= 0) {
        assert(Math.abs(snap.groups[item.groupIndex].size - action.size) < 0.01, "set-group-size-applied", JSON.stringify(snap.groups[item.groupIndex]));
      }
    } else if (action.op === "dragTab") {
      const source = snap.items.find(i => i.id === action.sourceId);
      const target = snap.items.find(i => i.id === action.targetId);
      if (source && target && source.visible && target.visible && action.sourceId !== action.targetId) {
        assert(source.groupIndex === target.groupIndex, "drag-tab-joins-target-group", `source=${source.groupIndex} target=${target.groupIndex}`);
        const group = snap.groups[source.groupIndex];
        assert(group.items.indexOf(action.sourceId) < group.items.indexOf(action.targetId), "drag-tab-inserted-before-target", JSON.stringify(group.items));
        assert(snap.activeId === action.sourceId, "drag-tab-activates-source", String(snap.activeId));
      }
    } else if (action.op === "closeAllGroupsButThis") {
      assert(snap.groups.length === 1, "close-all-leaves-one-group", JSON.stringify(snap.groups));
      const item = snap.items.find(i => i.id === action.id);
      if (item && item.visible) {
        assert(snap.groups[0].items.includes(action.id), "close-all-keeps-active-tab", JSON.stringify(snap.groups[0]));
        assert(snap.activeId === action.id, "close-all-keeps-active-item", String(snap.activeId));
      }
    } else if (action.op === "saveReload" && previousSig.length > 0) {
      assert(layoutSignature(snap) === previousSig, "save-reload-preserves-layout", `before=${previousSig} after=${layoutSignature(snap)}`);
    }
    w.state.layoutSig = layoutSignature(snap);
  },
  check(w) {
    const snap = w.snapshots.shell;
    assertInvariants(snap, "final");
    w.collect(snap.groups.length === 0 ? "hidden" : "docked");
  },
});
