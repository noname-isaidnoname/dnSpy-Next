import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: Search Results panel auto-refresh/clear behavior (document/assembly edits,
// explicit vs auto-loaded assembly loads, removals, workspace clear, scoped selection changes),
// driven through tests/DnSpy.App.TearHost.
type Act =
  | { op: "setKind"; index: number }
  | { op: "setScope"; index: number }
  | { op: "setQuery"; query: string; run?: boolean }
  | { op: "selectType"; assembly: "sample" | "core"; name: string }
  | { op: "modify"; newName: string }
  | { op: "openSecond"; autoLoaded?: boolean }
  | { op: "unloadSecond" }
  | { op: "clearAll" }
  | { op: "clearCommand" };
type Snap = {
  ok: boolean;
  query: string;
  kindIndex: number;
  scopeIndex: number;
  isSearching: boolean;
  hasSearched: boolean;
  resultCount: number;
  groupCount: number;
  status: string;
  assemblyCount: number;
  sampleLoaded: boolean;
  sampleHasTaskBoard: boolean;
  coreLoaded: boolean;
  selectedTypeName: string | null;
};
interface State {
  query: string;
  resultCount: number;
  hasSearched: boolean;
  coreLoaded: boolean;
  sampleHasTaskBoard: boolean;
}

const search = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "searchReset" });
    if (!reply.ok) throw new Error("search reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "setKind") reply = await app.harness.request({ op: "searchSetKind", index: action.index });
    else if (action.op === "setScope") reply = await app.harness.request({ op: "searchSetScope", index: action.index });
    else if (action.op === "setQuery") reply = await app.harness.request({ op: "searchSetQuery", query: action.query, run: action.run !== false });
    else if (action.op === "selectType") reply = await app.harness.request({ op: "searchSelectType", assembly: action.assembly, name: action.name });
    else if (action.op === "modify") reply = await app.harness.request({ op: "searchModify", newName: action.newName });
    else if (action.op === "openSecond") reply = await app.harness.request({ op: "searchOpenSecond", autoLoaded: action.autoLoaded === true });
    else if (action.op === "unloadSecond") reply = await app.harness.request({ op: "searchUnloadSecond" });
    else if (action.op === "clearAll") reply = await app.harness.request({ op: "searchClearAll" });
    else reply = await app.harness.request({ op: "searchClearCommand" });
    if (!reply.ok) throw new Error("search action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "searchSnapshot" })) as Snap,
});

export default test<Act, State, { search: typeof search }>({
  id: "search-panel-auto-refresh",
  maxSteps: 9,
  hosts: { search },
  state: () => ({ query: "", resultCount: 0, hasSearched: false, coreLoaded: false, sampleHasTaskBoard: true }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "setScope", index: 0 }, 2),
      choice<Act>({ op: "setScope", index: 1 }, 1),
      choice<Act>({ op: "setScope", index: 3 }, 2),
      choice<Act>({ op: "setQuery", query: "TaskBoard" }, 8),
      choice<Act>({ op: "setQuery", query: "AssemblySearchService" }, 3),
      choice<Act>({ op: "setQuery", query: "" }, 1),
      choice<Act>({ op: "selectType", assembly: "sample", name: "TaskBoard" }, 3),
      choice<Act>({ op: "selectType", assembly: "sample", name: "WorkItem" }, 2),
      choice<Act>({ op: "selectType", assembly: "core", name: "AssemblySearchService" }, 2),
      choice<Act>({ op: "modify", newName: "RenamedBoard" }, 5),
      choice<Act>({ op: "openSecond" }, 3),
      choice<Act>({ op: "openSecond", autoLoaded: true }, 1),
      choice<Act>({ op: "unloadSecond" }, 2),
      choice<Act>({ op: "clearCommand" }, 1),
      choice<Act>({ op: "clearAll" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.search.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const prev = { ...w.state };
    assert(!snap.isSearching, "search-settled", JSON.stringify(snap));
    if (action.op === "clearAll") {
      assert(snap.query === "" && snap.resultCount === 0 && !snap.hasSearched && snap.assemblyCount === 0,
        "clear-all-clears-search", JSON.stringify(snap));
      assert(snap.groupCount === 0, "clear-all-clears-groups", String(snap.groupCount));
    } else if (action.op === "clearCommand" || (action.op === "setQuery" && action.query === "")) {
      assert(snap.query === "" && snap.resultCount === 0 && !snap.hasSearched,
        "clear-query-clears-results", JSON.stringify(snap));
    } else if (action.op === "modify") {
      if (snap.sampleLoaded && prev.sampleHasTaskBoard && !snap.sampleHasTaskBoard &&
          snap.query === "TaskBoard" && snap.scopeIndex === 0) {
        assert(snap.resultCount < prev.resultCount, "document-modify-restarts-search",
          `before=${prev.resultCount} after=${snap.resultCount} ${JSON.stringify(snap)}`);
        assert(snap.hasSearched, "document-modify-reran-search", JSON.stringify(snap));
      }
    } else if (action.op === "openSecond") {
      if (action.autoLoaded === true) {
        if (!prev.coreLoaded && snap.coreLoaded) {
          assert(snap.resultCount === prev.resultCount, "auto-loaded-add-keeps-results", `before=${prev.resultCount} after=${snap.resultCount}`);
          assert(snap.hasSearched === prev.hasSearched, "auto-loaded-add-keeps-searched", String(snap.hasSearched));
        }
      } else if (snap.coreLoaded && snap.query === "AssemblySearchService" &&
                 snap.kindIndex === 1 && snap.scopeIndex === 0) {
        assert(snap.resultCount > 0, "explicit-add-restarts-search", JSON.stringify(snap));
      }
    } else if (action.op === "unloadSecond") {
      if (!snap.coreLoaded && snap.query === "AssemblySearchService" &&
          snap.kindIndex === 1 && snap.scopeIndex === 0) {
        assert(snap.resultCount === 0, "assembly-remove-restarts-search", JSON.stringify(snap));
      }
    } else if (action.op === "setQuery") {
      assert(snap.query === action.query, "set-query-applied", `${snap.query} != ${action.query}`);
      if (action.query === "TaskBoard" && snap.kindIndex === 1 && snap.scopeIndex === 0 && snap.sampleHasTaskBoard) {
        assert(snap.resultCount > 0, "query-taskboard-finds-type", JSON.stringify(snap));
      } else if (action.query === "AssemblySearchService" && snap.kindIndex === 1 && snap.scopeIndex === 0) {
        if (snap.coreLoaded)
          assert(snap.resultCount > 0, "query-core-finds-type", JSON.stringify(snap));
        else
          assert(snap.resultCount === 0, "query-core-absent", JSON.stringify(snap));
      }
    } else if (action.op === "setScope") {
      assert(snap.scopeIndex === action.index, "set-scope-applied", `${snap.scopeIndex} != ${action.index}`);
      if (snap.query === "TaskBoard" && snap.kindIndex === 1) {
        if (action.index === 3 && snap.selectedTypeName === "TaskBoard" && snap.sampleHasTaskBoard)
          assert(snap.resultCount > 0, "selected-type-scope-refreshes", JSON.stringify(snap));
        if (action.index === 3 && snap.selectedTypeName === "WorkItem")
          assert(snap.resultCount === 0, "selected-type-scope-excludes-taskboard", JSON.stringify(snap));
        if (action.index === 1 && snap.selectedTypeName === "AssemblySearchService" && snap.coreLoaded)
          assert(snap.resultCount === 0, "current-assembly-scope-excludes-taskboard", JSON.stringify(snap));
      }
    } else if (action.op === "selectType") {
      if (snap.selectedTypeName === action.name && snap.query === "TaskBoard" && snap.kindIndex === 1) {
        if (action.name === "WorkItem" && snap.scopeIndex === 3)
          assert(snap.resultCount === 0, "selection-change-restarts-selected-type", JSON.stringify(snap));
        if (action.name === "TaskBoard" && snap.scopeIndex === 3 && snap.sampleHasTaskBoard)
          assert(snap.resultCount > 0, "selection-change-back-restarts-selected-type", JSON.stringify(snap));
        if (action.name === "AssemblySearchService" && action.assembly === "core" && snap.scopeIndex !== 0)
          assert(snap.resultCount === 0, "selection-change-restarts-scoped-assembly", JSON.stringify(snap));
      }
    } else if (action.op === "setKind") {
      assert(snap.kindIndex === action.index, "set-kind-applied", `${snap.kindIndex} != ${action.index}`);
    }
    w.state.query = snap.query;
    w.state.resultCount = snap.resultCount;
    w.state.hasSearched = snap.hasSearched;
    w.state.coreLoaded = snap.coreLoaded;
    w.state.sampleHasTaskBoard = snap.sampleHasTaskBoard;
  },
  check(w) {
    const snap = w.snapshots.search;
    assert(!snap.isSearching, "final-search-settled", JSON.stringify(snap));
    assert(snap.query === w.state.query, "final-query-matches-oracle", `${snap.query} != ${w.state.query}`);
    assert(snap.resultCount === w.state.resultCount, "final-results-match-oracle", `${snap.resultCount} != ${w.state.resultCount}`);
    w.collect(snap.hasSearched ? "searched" : "idle");
  },
});
