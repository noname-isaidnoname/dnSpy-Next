import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: MainWindowViewModel tool-window docking groups + independent
// C#/VB REPL sessions (src/DnSpy.App/ViewModels/MainWindowViewModel.ToolWindows.cs,
// ReplSessionViewModel.cs), driven through tests/DnSpy.App.TearHost with a real MainWindow.
type Act =
  | { op: "show"; id: string }
  | { op: "move"; id: string; side: "Left" | "Right" | "Top" | "Bottom" }
  | { op: "hide"; id: string }
  | { op: "hideAll" }
  | { op: "newGroup"; orientation: "Horizontal" | "Vertical" }
  | { op: "moveAllNext" }
  | { op: "closeGroup" }
  | { op: "mergeGroups" }
  | { op: "moveGroupBefore"; targetId: string }
  | { op: "saveReload" }
  | { op: "setRepl"; language: "C#" | "VB"; code: string };
type SnapItem = { id: string; side: string; visible: boolean; active: boolean; groupIndex: number };
type SnapGroup = { side: string; order: number; active: boolean; activeId: string | null; size: number; items: string[] };
type Snap = {
  ok: boolean;
  items: SnapItem[];
  groups: SnapGroup[];
  orientations: Record<string, string>;
  sideSizes: Record<string, number>;
  activeId: string | null;
  activeGroupSide: string | null;
  csharpCode: string;
  vbCode: string;
  csharpOutput: string;
  vbOutput: string;
  legacyReplLanguage: string;
  settingsReplLanguage: string;
};
interface State {
  csCode: string;
  vbCode: string;
  layoutSig: string;
}

function layoutSignature(snap: Snap): string {
  const groups = [...snap.groups]
    .sort((a, b) => (a.side + ":" + a.order).localeCompare(b.side + ":" + b.order))
    .map(g => `${g.side}:${g.order}:${g.size.toFixed(2)}:${g.items.join(",")}`);
  const hidden = snap.items.filter(i => !i.visible).map(i => `${i.id}:${i.side}`).sort();
  const orientations = Object.keys(snap.orientations ?? {}).sort().map(k => `${k}:${snap.orientations[k]}`).join(",");
  const sideSizes = Object.keys(snap.sideSizes ?? {}).sort().map(k => `${k}:${snap.sideSizes[k].toFixed(1)}`).join(",");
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
    else if (action.op === "hide") reply = await app.harness.request({ op: "shellHide", id: action.id });
    else if (action.op === "hideAll") reply = await app.harness.request({ op: "shellHideAll" });
    else if (action.op === "newGroup") reply = await app.harness.request({ op: "shellNewGroup", orientation: action.orientation });
    else if (action.op === "moveAllNext") reply = await app.harness.request({ op: "shellMoveAllNext" });
    else if (action.op === "closeGroup") reply = await app.harness.request({ op: "shellCloseGroup" });
    else if (action.op === "mergeGroups") reply = await app.harness.request({ op: "shellMergeGroups" });
    else if (action.op === "moveGroupBefore") reply = await app.harness.request({ op: "shellMoveGroupBefore", targetId: action.targetId });
    else if (action.op === "saveReload") reply = await app.harness.request({ op: "shellSaveReload" });
    else reply = await app.harness.request({ op: "shellSetRepl", language: action.language, code: action.code });
    if (!reply.ok) throw new Error("shell action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "shellSnapshot" })) as Snap,
});

function assertInvariants(snap: Snap, tag: string) {
  const visible = snap.items.filter(i => i.visible);
  for (const item of snap.items) {
    if (item.visible) {
      assert(item.groupIndex >= 0 && item.groupIndex < snap.groups.length, "visible-" + tag + "-has-group-" + item.id, JSON.stringify(item));
      const group = snap.groups[item.groupIndex];
      assert(group.items.includes(item.id), "visible-" + tag + "-group-contains-" + item.id, JSON.stringify(group));
      assert(group.side === item.side, "visible-" + tag + "-group-side-matches-" + item.id, group.side + " vs " + item.side);
    } else {
      assert(item.groupIndex === -1, "hidden-" + tag + "-has-no-group-" + item.id, JSON.stringify(item));
      assert(!item.active, "hidden-" + tag + "-not-active-" + item.id, JSON.stringify(item));
    }
  }
  const seen = new Set<string>();
  for (const group of snap.groups) {
    assert(group.items.length > 0, "group-" + tag + "-nonempty", JSON.stringify(group));
    for (const id of group.items) {
      assert(!seen.has(id), "group-" + tag + "-unique-item-" + id, id);
      seen.add(id);
      const item = snap.items.find(i => i.id === id);
      assert(item !== undefined && item.visible && item.side === group.side, "group-" + tag + "-item-visible-side-" + id, JSON.stringify(group));
    }
  }
  assert(seen.size === visible.length, "group-" + tag + "-covers-visible", "seen=" + seen.size + " visible=" + visible.length);
  if (snap.activeId !== null) {
    const active = snap.items.find(i => i.id === snap.activeId);
    assert(active !== undefined && active.visible, "active-" + tag + "-visible", snap.activeId);
  }
}

export default test<Act, State, { shell: typeof shell }>({
  id: "shell-toolwindow-docking-and-separate-repl",
  maxSteps: 12,
  hosts: { shell },
  state: () => ({ csCode: "1 + 2", vbCode: "", layoutSig: "" }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "show", id: "Bookmarks" }, 3),
      choice<Act>({ op: "move", id: "Bookmarks", side: "Right" }, 2),
      choice<Act>({ op: "move", id: "Bookmarks", side: "Top" }, 2),
      choice<Act>({ op: "move", id: "Explorer", side: "Top" }, 2),
      choice<Act>({ op: "move", id: "Explorer", side: "Left" }, 1),
      choice<Act>({ op: "hide", id: "Bookmarks" }, 2),
      choice<Act>({ op: "newGroup", orientation: "Vertical" }, 3),
      choice<Act>({ op: "newGroup", orientation: "Horizontal" }, 1),
      choice<Act>({ op: "moveAllNext" }, 2),
      choice<Act>({ op: "mergeGroups" }, 1),
      choice<Act>({ op: "moveGroupBefore", targetId: "Bookmarks" }, 4),
      choice<Act>({ op: "moveGroupBefore", targetId: "Search" }, 4),
      choice<Act>({ op: "moveGroupBefore", targetId: "Output" }, 2),
      choice<Act>({ op: "saveReload" }, 6),
      choice<Act>({ op: "closeGroup" }, 1),
      choice<Act>({ op: "hideAll" }, 1),
      choice<Act>({ op: "show", id: "ReplVb" }, 1),
      choice<Act>({ op: "show", id: "Repl" }, 1),
      choice<Act>({ op: "setRepl", language: "C#", code: "cs-1" }, 1),
      choice<Act>({ op: "setRepl", language: "VB", code: "vb-1" }, 1),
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
    if (action.op === "saveReload" && previousSig.length > 0) {
      assert(layoutSignature(snap) === previousSig, "save-reload-preserves-toolwindow-order", `before=${previousSig} after=${layoutSignature(snap)}`);
      w.state.csCode = snap.csharpCode;
      w.state.vbCode = snap.vbCode;
    }
    if (action.op === "moveGroupBefore") {
      const targetItem = snap.items.find(i => i.id === action.targetId);
      const activeItem = snap.activeId ? snap.items.find(i => i.id === snap.activeId) : undefined;
      if (targetItem && activeItem && targetItem.groupIndex >= 0 && activeItem.groupIndex >= 0 && targetItem.groupIndex !== activeItem.groupIndex) {
        const activeGroup = snap.groups[activeItem.groupIndex];
        const targetGroup = snap.groups[targetItem.groupIndex];
        if (activeGroup && targetGroup && activeGroup.side === targetGroup.side)
          assert(activeGroup.order < targetGroup.order, "move-group-before-reorders", `active=${activeGroup.order} target=${targetGroup.order}`);
      }
    }
    w.state.layoutSig = layoutSignature(snap);
    if (action.op === "move") {
      const item = snap.items.find(i => i.id === action.id);
      assert(item !== undefined && item.side === action.side, "move-sets-side", JSON.stringify(item));
      if (item!.visible) {
        assert(snap.groups[item!.groupIndex]?.side === action.side, "move-group-matches-side", JSON.stringify(snap.groups[item!.groupIndex]));
        assert(snap.activeId === action.id, "move-activates-item", String(snap.activeId));
      }
    } else if (action.op === "hideAll") {
      assert(snap.items.every(i => !i.visible), "hide-all-hides-every-item", JSON.stringify(snap.items));
      assert(snap.groups.length === 0, "hide-all-removes-groups", JSON.stringify(snap.groups));
      assert(snap.activeId === null, "hide-all-clears-active", String(snap.activeId));
    } else if (action.op === "show") {
      const item = snap.items.find(i => i.id === action.id);
      assert(item !== undefined && item.visible, "show-makes-visible", JSON.stringify(item));
      assert(snap.activeId === action.id, "show-activates", String(snap.activeId));
    } else if (action.op === "hide") {
      const item = snap.items.find(i => i.id === action.id);
      assert(item !== undefined && !item.visible, "hide-hides-item", JSON.stringify(item));
    } else if (action.op === "mergeGroups") {
      const side = snap.activeGroupSide;
      if (side !== null)
        assert(snap.groups.filter(g => g.side === side).length <= 1, "merge-leaves-one-group-on-side", JSON.stringify(snap.groups));
    } else if (action.op === "setRepl") {
      if (action.language === "C#") {
        assert(snap.csharpCode === action.code, "csharp-code-set", snap.csharpCode);
        assert(snap.vbCode === w.state.vbCode, "csharp-code-does-not-change-vb", snap.vbCode);
        w.state.csCode = action.code;
      } else {
        assert(snap.vbCode === action.code, "vb-code-set", snap.vbCode);
        assert(snap.csharpCode === w.state.csCode, "vb-code-does-not-change-csharp", snap.csharpCode);
        w.state.vbCode = action.code;
      }
    }
    if (action.op === "show" && (action.id === "Repl" || action.id === "ReplVb")) {
      assert(snap.csharpCode === w.state.csCode && snap.vbCode === w.state.vbCode, "showing-repl-preserves-session-code", JSON.stringify(snap));
    }
  },
  check(w) {
    const snap = w.snapshots.shell;
    assertInvariants(snap, "final");
    assert(snap.csharpCode === w.state.csCode, "csharp-code-matches-oracle", snap.csharpCode + " != " + w.state.csCode);
    assert(snap.vbCode === w.state.vbCode, "vb-code-matches-oracle", snap.vbCode + " != " + w.state.vbCode);
    w.collect(snap.groups.length === 0 ? "hidden" : "docked");
  },
});
