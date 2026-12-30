import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: HexMetadataTable row model operations driven through tests/DnSpy.App.TearHost
// (table selection/decoded rows, sort table/selection, copy/paste records, Go to RID).
type Act =
  | { op: "selectTable"; table: string }
  | { op: "sortTable" }
  | { op: "sortSelection"; rows: number[] }
  | { op: "copy"; rows: number[] }
  | { op: "paste"; row: number }
  | { op: "goToRid"; rid: number };

type Snap = {
  ok: boolean;
  table: string;
  tables: string[];
  rowCount: number;
  rowSize: number;
  canSort: boolean;
  dirty: boolean;
  bytes: string;
  firstRowOffset: number;
  firstRowRid: number;
  firstRowToken: number;
  firstRowHex: string;
  secondRowHex: string;
  thirdRowHex: string;
  clipboard: string;
  selected?: boolean;
  sorted?: boolean;
  error?: string | null;
  pasted?: boolean;
  pastedRows?: number;
  found?: boolean;
  rid?: number;
  token?: number;
  offset?: number;
};

interface State {
  table: string;
  rowCount: number;
  rowSize: number;
  canSort: boolean;
  clipboard: string;
  dirty: boolean;
  selectedRows: number[];
  row1Hex: string;
  row2Hex: string;
}

const hm = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "hmReset", assemblyBytes: true, table: "CustomAttribute" });
    if (!reply.ok) throw new Error("metadata reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "selectTable") reply = await app.harness.request({ op: "hmSelectTable", table: action.table });
    else if (action.op === "sortTable") reply = await app.harness.request({ op: "hmSortTable" });
    else if (action.op === "sortSelection") reply = await app.harness.request({ op: "hmSortSelection", rows: action.rows });
    else if (action.op === "copy") reply = await app.harness.request({ op: "hmCopy", rows: action.rows });
    else if (action.op === "paste") reply = await app.harness.request({ op: "hmPaste", row: action.row });
    else reply = await app.harness.request({ op: "hmGoToRid", rid: action.rid });
    if (!reply.ok) throw new Error("metadata action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "hmSnapshot" })) as Snap,
});

export default test<Act, State, { hm: typeof hm }>({
  id: "hex-metadata-table-operations",
  maxSteps: 10,
  hosts: { hm },
  state: () => ({
    table: "CustomAttribute",
    rowCount: -1,
    rowSize: 0,
    canSort: true,
    clipboard: "",
    dirty: false,
    selectedRows: [],
    row1Hex: "",
    row2Hex: "",
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "selectTable", table: "TypeDef" }, 2),
      choice<Act>({ op: "selectTable", table: "CustomAttribute" }, 2),
      choice<Act>({ op: "selectTable", table: "Method" }, 1),
      choice<Act>({ op: "selectTable", table: "Module" }, 1),
      choice<Act>({ op: "sortTable" }, 2),
      choice<Act>({ op: "sortSelection", rows: [0, 1] }, 1),
      choice<Act>({ op: "sortSelection", rows: [0, 2] }, 1),
      choice<Act>({ op: "copy", rows: [0] }, 2),
      choice<Act>({ op: "copy", rows: [0, 1] }, 1),
      choice<Act>({ op: "paste", row: 1 }, 2),
      choice<Act>({ op: "goToRid", rid: 1 }, 2),
      choice<Act>({ op: "goToRid", rid: 999999 }, 1),
    ];
  },
  act(w, action) {
    w.hosts.hm.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assert(snap.tables.includes("TypeDef") && snap.tables.includes("CustomAttribute"), "tables-discovered", JSON.stringify(snap.tables));
    if (action.op === "selectTable") {
      assert(snap.selected === true, "select-table-succeeds", `table=${action.table}`);
      assert(snap.table === action.table, "table-selected", `${snap.table} != ${action.table}`);
      w.state.table = snap.table;
    } else if (action.op === "sortTable") {
      const expected = snap.canSort && snap.rowCount > 1;
      assert(snap.sorted === expected, "sort-table-stability", `sorted=${snap.sorted} expected=${expected} error=${snap.error}`);
    } else if (action.op === "sortSelection") {
      const contiguous = action.rows.length > 1 && action.rows[action.rows.length - 1] - action.rows[0] + 1 === new Set(action.rows).size;
      const expected = snap.canSort && contiguous && snap.rowCount >= Math.max(...action.rows) + 1;
      assert(snap.sorted === expected, "sort-selection-requires-contiguous", `sorted=${snap.sorted} expected=${expected} error=${snap.error}`);
      if (!expected) assert(!!snap.error, "sort-selection-error-reported", `no error for rows=${action.rows}`);
    } else if (action.op === "copy") {
      const validRows = action.rows.filter(i => i >= 0 && i < snap.rowCount).length;
      const expectedLen = validRows * snap.rowSize * 2;
      assert(snap.clipboard.length === expectedLen, "copy-records-hex-length", `len=${snap.clipboard.length} expected=${expectedLen}`);
      assert(/^[0-9A-F]*$/.test(snap.clipboard), "copy-records-hex-uppercase", snap.clipboard.slice(0, 16));
      w.state.clipboard = snap.clipboard;
    } else if (action.op === "paste") {
      const row = snap.rowCount > action.row ? action.row : -1;
      const validRow = row >= 0;
      const clip = w.state.clipboard;
      const validClip = clip.length > 0 && snap.rowSize > 0 && clip.length % (snap.rowSize * 2) === 0;
      const fits = validRow && validClip && action.row + clip.length / (snap.rowSize * 2) <= snap.rowCount;
      const rowsPasted = validClip ? clip.length / (snap.rowSize * 2) : 0;
      const targetRows = [w.state.row1Hex, w.state.row2Hex].slice(0, rowsPasted);
      const noChange = validClip && validRow && targetRows.length === rowsPasted &&
        targetRows.every((h, i) => h !== "" && h === clip.slice(i * snap.rowSize * 2, (i + 1) * snap.rowSize * 2));
      const expected = validRow && validClip && fits && clip.length > 0 && (snap.rowCount > 1) && !noChange;
      if (expected) {
        assert(snap.pasted === true, "paste-records-succeeds", `error=${snap.error}`);
        assert(snap.dirty === true, "paste-marks-dirty", "dirty=false after paste");
        assert(snap.pastedRows === clip.length / (snap.rowSize * 2), "paste-row-count", `${snap.pastedRows}`);
        w.state.dirty = true;
      } else if (!validClip || !validRow || noChange) {
        assert(snap.pasted === false, "paste-invalid-rejected", `pasted=${snap.pasted}`);
        if (!noChange) assert(!!snap.error, "paste-invalid-error", "no error");
      }
    } else if (action.op === "goToRid") {
      if (action.rid >= 1 && action.rid <= snap.rowCount) {
        assert(snap.found === true, "goto-rid-found", `rid=${action.rid}`);
        assert(snap.rid === action.rid, "goto-rid-id", `${snap.rid} != ${action.rid}`);
        assert(snap.token === ((({ TypeDef: 0x02000000, Method: 0x06000000, CustomAttribute: 0x0C000000, Module: 0x00000000 } as Record<string, number>)[snap.table] ?? 0) + action.rid), "goto-rid-token", `table=${snap.table} token=0x${(snap.token ?? 0).toString(16)}`);
      } else {
        assert(snap.found === false, "goto-rid-rejects-out-of-range", `rid=${action.rid}`);
        assert(!!snap.error, "goto-rid-error", "no error");
      }
    }
    w.state.table = snap.table;
    w.state.rowCount = snap.rowCount;
    w.state.rowSize = snap.rowSize;
    w.state.canSort = snap.canSort;
    w.state.clipboard = snap.clipboard;
    w.state.row1Hex = snap.secondRowHex;
    w.state.row2Hex = snap.thirdRowHex;
  },
  check(w) {
    const snap = w.snapshots.hm;
    assert(snap.table === w.state.table, "table-matches-oracle", `${snap.table} != ${w.state.table}`);
    if (w.state.rowCount >= 0)
      assert(snap.rowCount === w.state.rowCount, "row-count-matches-oracle", `${snap.rowCount} != ${w.state.rowCount}`);
    assert(snap.canSort === w.state.canSort, "sortable-matches-oracle", `${snap.canSort}`);
    assert(snap.rowSize > 0, "row-size-positive", `rowSize=${snap.rowSize}`);
    assert(snap.firstRowRid === (snap.rowCount > 0 ? 1 : 0), "first-row-rid", `${snap.firstRowRid}`);
    assert(snap.firstRowHex.length === snap.rowSize * 2, "first-row-hex", `${snap.firstRowHex.length}`);
    assert(snap.dirty === w.state.dirty || snap.dirty, "dirty-monotonic", `dirty=${snap.dirty} state=${w.state.dirty}`);
    w.collect(snap.canSort ? "sortable" : "unsortable");
  },
});
