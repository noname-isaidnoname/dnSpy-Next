import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: MainWindowViewModel.StringSearcherPanelViewModel persistence and
// client-side filtering/sorting (tests/DnSpy.App.TearHost opens the sample assembly).
type Act =
  | { op: "setQuery"; query: string }
  | { op: "setFilter"; filter: string }
  | { op: "setOption"; name: "wholeWord" | "showCompilerGenerated" | "matchCase"; value: boolean }
  | { op: "sort"; column: "Literal" | "Referrer" }
  | { op: "reload" };
type Snap = {
  ok: boolean;
  query: string;
  filterText: string;
  resultCount: number;
  literals: string[];
  hasSearched: boolean;
  isScanning: boolean;
  regexError: string;
  matchCase: boolean;
  wholeWord: boolean;
  useRegex: boolean;
  matchFormattedString: boolean;
  showCompilerGenerated: boolean;
  sortColumn: string;
  sortAscending: boolean;
  settingsQuery: string;
};
interface State {
  filter: string;
  sortColumn: string;
  sortAscending: boolean;
}

const ss = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "ssReset" });
    if (!reply.ok) throw new Error("string searcher reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "setQuery") reply = await app.harness.request({ op: "ssSetQuery", query: action.query });
    else if (action.op === "setFilter") reply = await app.harness.request({ op: "ssSetFilter", filter: action.filter });
    else if (action.op === "setOption") reply = await app.harness.request({ op: "ssSetOption", name: action.name, value: action.value });
    else if (action.op === "sort") reply = await app.harness.request({ op: "ssSort", column: action.column });
    else reply = await app.harness.request({ op: "ssReload" });
    if (!reply.ok) throw new Error("string searcher action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "ssSnapshot" })) as Snap,
});

export default test<Act, State, { ss: typeof ss }>({
  id: "string-searcher-query-persistence",
  maxSteps: 10,
  hosts: { ss },
  state: () => ({ filter: "", sortColumn: "", sortAscending: true }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "setQuery", query: "critical:" }, 2),
      choice<Act>({ op: "setQuery", query: "definitely-no-such-string" }, 2),
      choice<Act>({ op: "setQuery", query: "" }, 1),
      choice<Act>({ op: "setFilter", filter: "critical:" }, 2),
      choice<Act>({ op: "setFilter", filter: "definitely-no-such-string" }, 1),
      choice<Act>({ op: "setFilter", filter: "" }, 2),
      choice<Act>({ op: "setOption", name: "wholeWord", value: true }, 1),
      choice<Act>({ op: "setOption", name: "wholeWord", value: false }, 1),
      choice<Act>({ op: "setOption", name: "showCompilerGenerated", value: false }, 1),
      choice<Act>({ op: "setOption", name: "showCompilerGenerated", value: true }, 1),
      choice<Act>({ op: "sort", column: "Literal" }, 1),
      choice<Act>({ op: "sort", column: "Referrer" }, 1),
      choice<Act>({ op: "reload" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.ss.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assert(!snap.isScanning, "action-finishes-scan", "string searcher scan did not finish for action " + action.op);
    if (action.op === "setQuery") {
      assert(snap.query === action.query, "query-set", `expected query ${action.query}, got ${snap.query}`);
      assert(snap.settingsQuery === action.query, "query-persists", `settings query ${snap.settingsQuery} != ${action.query}`);
      assert(snap.filterText === w.state.filter, "query-keeps-filter", `filter ${snap.filterText} != ${w.state.filter}`);
      assert(snap.hasSearched, "query-runs-search", "setQuery left HasSearched false");
      if (w.state.filter === "definitely-no-such-string") {
        assert(snap.resultCount === 0, "excluding-filter-hides-query-results", `resultCount=${snap.resultCount}`);
      } else if (w.state.filter === "critical:") {
        assert(snap.resultCount > 0, "critical-filter-overrides-query", `resultCount=${snap.resultCount}`);
      } else if (action.query === "definitely-no-such-string") {
        assert(snap.resultCount === 0, "missing-query-finds-nothing", `resultCount=${snap.resultCount}`);
      } else if (action.query === "critical:") {
        assert(snap.resultCount > 0, "critical-query-finds-results", `resultCount=${snap.resultCount}`);
        assert(snap.literals.every(l => l.toLowerCase().includes("critical:")), "critical-results-match-query", `non-matching literal in ${JSON.stringify(snap.literals.slice(0, 3))}`);
      } else if (action.query === "") {
        assert(snap.resultCount > 0, "empty-query-lists-all-strings", `resultCount=${snap.resultCount}`);
      }
    } else if (action.op === "setFilter") {
      assert(snap.filterText === action.filter, "filter-set", `expected filter ${action.filter}, got ${snap.filterText}`);
      if (!snap.hasSearched) {
        assert(snap.resultCount === 0, "unsearched-filter-has-no-results", `resultCount=${snap.resultCount}`);
      } else if (action.filter === "definitely-no-such-string") {
        assert(snap.resultCount === 0, "missing-filter-hides-results", `resultCount=${snap.resultCount}`);
      } else if (action.filter === "critical:") {
        assert(snap.resultCount > 0, "critical-filter-keeps-results", `resultCount=${snap.resultCount}`);
      } else if (action.filter === "" && snap.query === "definitely-no-such-string") {
        assert(snap.resultCount === 0, "cleared-filter-reveals-missing-query", `resultCount=${snap.resultCount}`);
      } else if (action.filter === "" && snap.query !== "definitely-no-such-string") {
        assert(snap.resultCount > 0, "cleared-filter-shows-query-results", `resultCount=${snap.resultCount}`);
      }
      w.state.filter = action.filter;
    } else if (action.op === "setOption") {
      assert((snap[action.name] as boolean) === action.value, "option-set", `expected ${action.name}=${action.value}`);
      assert(snap.settingsQuery === snap.query, "option-toggle-persists-query", `settings ${snap.settingsQuery} != query ${snap.query}`);
      assert(snap.filterText === w.state.filter, "option-keeps-filter", `filter ${snap.filterText} != ${w.state.filter}`);
    } else if (action.op === "sort") {
      const expectedAscending = w.state.sortColumn === action.column ? !w.state.sortAscending : true;
      assert(snap.sortColumn === action.column, "sort-column-set", `expected ${action.column}, got ${snap.sortColumn}`);
      assert(snap.sortAscending === expectedAscending, "sort-direction-toggles", `expected ascending=${expectedAscending}`);
      assert(snap.filterText === w.state.filter, "sort-keeps-filter", `filter ${snap.filterText} != ${w.state.filter}`);
      w.state.sortColumn = action.column;
      w.state.sortAscending = expectedAscending;
    } else if (action.op === "reload") {
      assert(snap.filterText === "", "reload-starts-without-stale-filter", `reload loaded filterText=${snap.filterText}`);
      assert(snap.query === snap.settingsQuery, "reload-restores-query", `query=${snap.query} settings=${snap.settingsQuery}`);
      w.state.filter = "";
      w.state.sortColumn = "";
      w.state.sortAscending = true;
    }
  },
  check(w) {
    const snap = w.snapshots.ss;
    assert(snap.filterText === w.state.filter, "filter-matches-oracle", `filter=${snap.filterText} expected=${w.state.filter}`);
    assert(snap.settingsQuery === snap.query, "settings-query-matches-query", `settings=${snap.settingsQuery} query=${snap.query}`);
    w.collect(snap.resultCount === 0 ? "empty" : "results");
  },
});
