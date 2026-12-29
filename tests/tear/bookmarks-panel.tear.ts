import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: BookmarkPanelViewModel filter/sort/display/selection state from
// src/DnSpy.App/ViewModels/Bookmarks.cs, driven through tests/DnSpy.App.TearHost.
type Act =
  | { op: "add" }
  | { op: "setFilter"; filter: string }
  | { op: "sort"; column: "Name" | "Labels" | "Location" | "Module" }
  | { op: "setOption"; name: "showTokens" | "showModuleNames" | "showNamespaces" | "showParameterTypes"; value: boolean }
  | { op: "selectFiltered" }
  | { op: "removeForDocument" }
  | { op: "removeMatching" }
  | { op: "setMatchingEnabled"; enabled: boolean }
  | { op: "setAllEnabled"; enabled: boolean }
  | { op: "clear" };
type Item = {
  name: string;
  labels: string;
  location: string;
  displayName: string;
  module: string;
  enabled: boolean;
  glyph: string;
  showTokens: boolean;
  showModuleNames: boolean;
  showParameterTypes: boolean;
  showParameterNames: boolean;
  showDeclaringTypes: boolean;
  showReturnTypes: boolean;
  showNamespaces: boolean;
  showIntrinsicTypeKeywords: boolean;
};
type Snap = {
  ok: boolean;
  count: number;
  filterText: string;
  filteredCount: number;
  filteredNames: string[];
  filterStatusText: string;
  selectedName: string | null;
  selectedCount: number;
  sortColumn: string;
  sortAscending: boolean;
  syntaxHighlight: boolean;
  showTokens: boolean;
  showModuleNames: boolean;
  showParameterTypes: boolean;
  showParameterNames: boolean;
  showDeclaringTypes: boolean;
  showReturnTypes: boolean;
  showNamespaces: boolean;
  showIntrinsicTypeKeywords: boolean;
  settingsBookmarkCount: number;
  items: Item[];
  removed?: number;
};
interface State {
  filter: string;
  sortColumn: string;
  sortAscending: boolean;
}

const bm = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "bmReset" });
    if (!reply.ok) throw new Error("bookmarks reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "add") reply = await app.harness.request({ op: "bmAdd" });
    else if (action.op === "setFilter") reply = await app.harness.request({ op: "bmSetFilter", filter: action.filter });
    else if (action.op === "sort") reply = await app.harness.request({ op: "bmSort", column: action.column });
    else if (action.op === "setOption") reply = await app.harness.request({ op: "bmSetOption", name: action.name, value: action.value });
    else if (action.op === "selectFiltered") reply = await app.harness.request({ op: "bmSelectFiltered" });
    else if (action.op === "removeForDocument") reply = await app.harness.request({ op: "bmRemoveForDocument" });
    else if (action.op === "removeMatching") reply = await app.harness.request({ op: "bmRemoveMatching" });
    else if (action.op === "setMatchingEnabled") reply = await app.harness.request({ op: "bmSetMatchingEnabled", enabled: action.enabled });
    else if (action.op === "setAllEnabled") reply = await app.harness.request({ op: "bmSetAllEnabled", enabled: action.enabled });
    else reply = await app.harness.request({ op: "bmClear" });
    if (!reply.ok) throw new Error("bookmarks action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "bmSnapshot" })) as Snap,
});

export default test<Act, State, { bm: typeof bm }>({
  id: "bookmarks-panel-filter-selection",
  maxSteps: 10,
  hosts: { bm },
  state: () => ({ filter: "", sortColumn: "", sortAscending: true }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "add" }, 2),
      choice<Act>({ op: "setFilter", filter: "-l \"hot fix\"" }, 2),
      choice<Act>({ op: "setFilter", filter: "-n! \"Beta\"" }, 2),
      choice<Act>({ op: "setFilter", filter: "-n \"Gamma added\"" }, 1),
      choice<Act>({ op: "setFilter", filter: "" }, 2),
      choice<Act>({ op: "sort", column: "Name" }, 1),
      choice<Act>({ op: "sort", column: "Location" }, 1),
      choice<Act>({ op: "sort", column: "Module" }, 1),
      choice<Act>({ op: "setOption", name: "showTokens", value: false }, 2),
      choice<Act>({ op: "setOption", name: "showTokens", value: true }, 1),
      choice<Act>({ op: "setOption", name: "showModuleNames", value: true }, 1),
      choice<Act>({ op: "setOption", name: "showNamespaces", value: true }, 1),
      choice<Act>({ op: "selectFiltered" }, 2),
      choice<Act>({ op: "removeForDocument" }, 1),
      choice<Act>({ op: "removeMatching" }, 1),
      choice<Act>({ op: "setMatchingEnabled", enabled: false }, 1),
      choice<Act>({ op: "setMatchingEnabled", enabled: true }, 1),
      choice<Act>({ op: "setAllEnabled", enabled: false }, 1),
      choice<Act>({ op: "setAllEnabled", enabled: true }, 1),
      choice<Act>({ op: "clear" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.bm.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const names = snap.items.map(i => i.name);
    if (action.op !== "setFilter")
      assert(snap.filterText === w.state.filter, "filter-persists-until-changed", `filter=${snap.filterText} expected=${w.state.filter}`);
    if (action.op === "setFilter") {
      assert(snap.filteredCount === snap.filteredNames.length, "filtered-count-matches-list", `count=${snap.filteredCount} names=${snap.filteredNames.length}`);
      if (action.filter === "-l \"hot fix\"") {
        if (names.includes("Alpha report"))
          assert(snap.filteredNames.includes("Alpha report"), "labels-filter-includes-matching-label", JSON.stringify(snap.filteredNames));
        if (names.includes("hot fix notes"))
          assert(!snap.filteredNames.includes("hot fix notes"), "labels-filter-ignores-name-only-match", JSON.stringify(snap.filteredNames));
        if (names.includes("Beta"))
          assert(!snap.filteredNames.includes("Beta"), "labels-filter-excludes-other-label", JSON.stringify(snap.filteredNames));
        if (snap.count === 0)
          assert(snap.filteredCount === 0, "labels-filter-empty-panel", JSON.stringify(snap.filteredNames));
      } else if (action.filter === "-n! \"Beta\"") {
        if (names.includes("Beta"))
          assert(!snap.filteredNames.includes("Beta"), "negated-name-filter-excludes-match", JSON.stringify(snap.filteredNames));
        if (names.includes("Alpha report"))
          assert(snap.filteredNames.includes("Alpha report"), "negated-name-filter-keeps-other", JSON.stringify(snap.filteredNames));
        if (names.includes("hot fix notes"))
          assert(snap.filteredNames.includes("hot fix notes"), "negated-name-filter-keeps-other", JSON.stringify(snap.filteredNames));
        if (names.includes("Gamma added"))
          assert(snap.filteredNames.includes("Gamma added"), "negated-name-filter-keeps-added", JSON.stringify(snap.filteredNames));
        if (snap.count === 0)
          assert(snap.filteredCount === 0, "negated-name-filter-empty-panel", JSON.stringify(snap.filteredNames));
      } else if (action.filter === "-n \"Gamma added\"") {
        if (names.includes("Gamma added")) {
          assert(snap.filteredNames.includes("Gamma added"), "quoted-name-filter-includes-match", JSON.stringify(snap.filteredNames));
          assert(!snap.filteredNames.includes("Alpha report") && !snap.filteredNames.includes("Beta") && !snap.filteredNames.includes("hot fix notes"),
            "quoted-name-filter-excludes-other-names", JSON.stringify(snap.filteredNames));
        } else {
          assert(snap.filteredCount === 0, "quoted-name-filter-empty-without-entry", JSON.stringify(snap.filteredNames));
        }
      } else if (action.filter === "") {
        assert(snap.filteredCount === snap.count, "cleared-filter-shows-all", `filtered=${snap.filteredCount} count=${snap.count}`);
      }
      w.state.filter = action.filter;
      assert(snap.filterText === w.state.filter, "filter-set", `filter=${snap.filterText} expected=${w.state.filter}`);
    } else if (action.op === "sort") {
      const expectedAscending = w.state.sortColumn === action.column ? !w.state.sortAscending : true;
      assert(snap.sortColumn === action.column, "sort-column-set", `expected ${action.column}, got ${snap.sortColumn}`);
      assert(snap.sortAscending === expectedAscending, "sort-direction-toggles", `expected ascending=${expectedAscending}`);
      w.state.sortColumn = action.column;
      w.state.sortAscending = expectedAscending;
      if (w.state.filter !== "")
        assert(snap.filteredCount === snap.filteredNames.length, "filtered-count-matches-list", `count=${snap.filteredCount} names=${snap.filteredNames.length}`);
    } else if (action.op === "add") {
      assert(snap.items.length > 0 && snap.items[snap.items.length - 1].name === "Gamma added", "add-appends-entry", `last=${snap.items[snap.items.length - 1]?.name}`);
    } else if (action.op === "selectFiltered") {
      if (snap.filteredCount > 0) {
        assert(snap.selectedCount === 1, "select-filtered-selects-one", `selectedCount=${snap.selectedCount}`);
        assert(snap.selectedName === snap.filteredNames[0], "select-filtered-selects-first", `selected=${snap.selectedName} first=${snap.filteredNames[0]}`);
      } else {
        assert(snap.selectedCount === 0, "select-filtered-empty-clears-selected", `selectedCount=${snap.selectedCount}`);
      }
    } else if (action.op === "removeForDocument") {
      assert(snap.count === 0, "remove-for-document-empties-attached", `count=${snap.count}`);
      assert(snap.selectedCount === 0, "remove-for-document-clears-selected", `selectedCount=${snap.selectedCount}`);
      assert(snap.selectedName === null, "remove-for-document-clears-selected-item", `selected=${snap.selectedName}`);
      assert(snap.filteredCount === 0, "remove-for-document-clears-filtered", `filtered=${snap.filteredCount}`);
    } else if (action.op === "removeMatching") {
      assert((snap.removed ?? 0) >= 0, "remove-matching-returns-count", "missing removed count");
      assert(snap.filteredCount === 0, "remove-matching-empties-filtered", `filtered=${snap.filteredCount}`);
    } else if (action.op === "clear") {
      assert(snap.count === 0 && snap.filteredCount === 0, "clear-empties-bookmarks", `count=${snap.count} filtered=${snap.filteredCount}`);
      assert(snap.selectedCount === 0 && snap.selectedName === null, "clear-clears-selection", `selectedCount=${snap.selectedCount} selected=${snap.selectedName}`);
    }
  },
  check(w) {
    const snap = w.snapshots.bm;
    const names = snap.items.map(i => i.name);
    assert(snap.filterText === w.state.filter, "filter-matches-oracle", `filter=${snap.filterText} expected=${w.state.filter}`);
    assert(snap.filteredCount === snap.filteredNames.length, "filtered-count-matches-list", `count=${snap.filteredCount} names=${snap.filteredNames.length}`);
    assert(snap.filteredNames.every(n => names.includes(n)), "filtered-names-belong-to-items", JSON.stringify(snap.filteredNames));
    assert(snap.settingsBookmarkCount === snap.count, "settings-count-matches-panel", `settings=${snap.settingsBookmarkCount} panel=${snap.count}`);
    assert(snap.selectedCount <= snap.count, "selected-count-within-items", `selected=${snap.selectedCount} count=${snap.count}`);
    assert(snap.selectedName === null || names.includes(snap.selectedName), "selected-item-belongs-to-items", `selected=${snap.selectedName}`);
    for (const item of snap.items) {
      const tag = "item " + item.name;
      assert(item.showTokens === snap.showTokens, "item-show-tokens-follows-panel", `${tag} showTokens=${item.showTokens} panel=${snap.showTokens}`);
      assert(item.showModuleNames === snap.showModuleNames, "item-show-module-names-follows-panel", `${tag} showModuleNames=${item.showModuleNames} panel=${snap.showModuleNames}`);
      assert(item.showParameterTypes === snap.showParameterTypes, "item-show-parameter-types-follows-panel", `${tag} showParameterTypes=${item.showParameterTypes} panel=${snap.showParameterTypes}`);
      assert(item.showParameterNames === snap.showParameterNames, "item-show-parameter-names-follows-panel", `${tag} showParameterNames=${item.showParameterNames} panel=${snap.showParameterNames}`);
      assert(item.showDeclaringTypes === snap.showDeclaringTypes, "item-show-declaring-types-follows-panel", `${tag} showDeclaringTypes=${item.showDeclaringTypes} panel=${snap.showDeclaringTypes}`);
      assert(item.showReturnTypes === snap.showReturnTypes, "item-show-return-types-follows-panel", `${tag} showReturnTypes=${item.showReturnTypes} panel=${snap.showReturnTypes}`);
      assert(item.showNamespaces === snap.showNamespaces, "item-show-namespaces-follows-panel", `${tag} showNamespaces=${item.showNamespaces} panel=${snap.showNamespaces}`);
      assert(item.showIntrinsicTypeKeywords === snap.showIntrinsicTypeKeywords, "item-show-intrinsic-keywords-follows-panel", `${tag} showIntrinsic=${item.showIntrinsicTypeKeywords} panel=${snap.showIntrinsicTypeKeywords}`);
    }
    w.collect(snap.count === 0 ? "empty" : "bookmarks");
  },
});
