import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Initial layout:
// 0..3: 4A 5B 00 00 (bytes wildcard target)
// 4..11: eight AA bytes (overlapping AA AA / non-overlapping replace all)
// 12..16: "HeLLo" UTF-8
// 17..20: "Hi" UTF-16 LE
// 21..24: "Hi" UTF-16 BE
// 25..32: 34 12 | 12 34 | 78 56 BC 9A (UInt16 LE/BE, Int16 LE)
// 33..34: 4A 5B (second wildcard target)
const INITIAL_HEX =
  "4A5B0000" +
  "AAAAAAAAAAAAAAAA" +
  "48654C4C6F" +
  "48006900" +
  "00480069" +
  "341212347856BC9A" +
  "4A5B";

type Act =
  | { op: "reset" }
  | { op: "select"; offset: number; length: number }
  | { op: "find"; kind: string; search: string; matchCase?: boolean; bigEndian?: boolean; forward?: boolean }
  | { op: "findSelected"; forward?: boolean }
  | { op: "replaceNext"; kind: string; search: string; replace: string; matchCase?: boolean; bigEndian?: boolean }
  | { op: "replaceAll"; kind: string; search: string; replace: string; matchCase?: boolean; bigEndian?: boolean }
  | { op: "clear" };

type Snap = {
  ok: boolean;
  bytes: string;
  caret: number;
  hasSelection: boolean;
  selectionStart: number;
  selectionEnd: number;
  selectionLength: number;
  searchKind: string;
  searchMatchCase: boolean;
  searchBigEndian: boolean;
  searchPatternBytes: number;
  searchMatchCount: number;
  activeSearchOffset: number;
  activeSearchMatchNumber: number;
  searchMatchOffsets: number[];
  lastSearchError: string;
  lastReplaced: boolean;
  lastReplaceOffset: number;
  lastReplaceCount: number;
  action?: string;
  offset?: number;
  error?: string;
  dirty: boolean;
};

interface State {
  bytes: string;
  hasSelection: boolean;
  selectionStart: number;
  selectionLength: number;
  matchCount: number;
  activeOffset: number;
  patternBytes: number;
  lastError: string;
}

const ui = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "hvReset", hex: INITIAL_HEX });
    if (!reply.ok) throw new Error("hex reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    const h = app.harness;
    let reply: any;
    if (action.op === "reset") reply = await h.request({ op: "hvReset", hex: INITIAL_HEX });
    else if (action.op === "select") reply = await h.request({ op: "hvSelect", offset: action.offset, length: action.length });
    else if (action.op === "findSelected") reply = await h.request({ op: "hvSearch", action: "findSelected", forward: action.forward ?? true });
    else if (action.op === "clear") reply = await h.request({ op: "hvSearch", action: "clear" });
    else if (action.op === "find") {
      reply = await h.request({
        op: "hvSearch", action: "find", kind: action.kind, search: action.search,
        matchCase: action.matchCase ?? false, bigEndian: action.bigEndian ?? false, forward: action.forward ?? true,
      });
    } else if (action.op === "replaceNext") {
      reply = await h.request({
        op: "hvSearch", action: "replaceNext", kind: action.kind, search: action.search, replace: action.replace,
        matchCase: action.matchCase ?? false, bigEndian: action.bigEndian ?? false,
      });
    } else {
      reply = await h.request({
        op: "hvSearch", action: "replaceAll", kind: action.kind, search: action.search, replace: action.replace,
        matchCase: action.matchCase ?? false, bigEndian: action.bigEndian ?? false,
      });
    }
    if (!reply.ok) throw new Error("hex search action failed: " + JSON.stringify(action) + " -> " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "hvSnapshot" })) as Snap,
});

function sync(s: State, snap: Snap) {
  s.bytes = snap.bytes;
  s.hasSelection = snap.hasSelection;
  s.selectionStart = snap.selectionStart;
  s.selectionLength = snap.selectionLength;
  s.matchCount = snap.searchMatchCount;
  s.activeOffset = snap.activeSearchOffset;
  s.patternBytes = snap.searchPatternBytes;
  s.lastError = snap.lastSearchError;
}

export default test<Act, State, { ui: typeof ui }>({
  id: "hex-search-replace",
  maxSteps: 12,
  hosts: { ui },
  state: () => ({
    bytes: INITIAL_HEX,
    hasSelection: false,
    selectionStart: 0,
    selectionLength: 0,
    matchCount: 0,
    activeOffset: -1,
    patternBytes: 0,
    lastError: "",
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "select", offset: 12, length: 5 }, 2),
      choice<Act>({ op: "select", offset: 0, length: 2 }, 1),
      choice<Act>({ op: "find", kind: "Bytes", search: "4? 5?" }, 3),
      choice<Act>({ op: "find", kind: "Bytes", search: "4? 5?", forward: false }, 2),
      choice<Act>({ op: "find", kind: "Bytes", search: "ZZ" }, 2),
      choice<Act>({ op: "find", kind: "Utf8String", search: "hello", matchCase: false }, 2),
      choice<Act>({ op: "find", kind: "Utf8String", search: "hello", matchCase: true }, 2),
      choice<Act>({ op: "find", kind: "Utf8String", search: "HeLLo", matchCase: true }, 1),
      choice<Act>({ op: "find", kind: "Utf16String", search: "hi", matchCase: false, bigEndian: false }, 2),
      choice<Act>({ op: "find", kind: "Utf16String", search: "hi", matchCase: false, bigEndian: true }, 2),
      choice<Act>({ op: "find", kind: "UInt16", search: "0x1234", bigEndian: false }, 2),
      choice<Act>({ op: "find", kind: "UInt16", search: "0x1234", bigEndian: true }, 2),
      choice<Act>({ op: "find", kind: "Int16", search: "0x5678", bigEndian: false }, 1),
      choice<Act>({ op: "find", kind: "Byte", search: "300" }, 1),
      choice<Act>({ op: "findSelected", forward: true }, 2),
      choice<Act>({ op: "findSelected", forward: false }, 1),
      choice<Act>({ op: "replaceNext", kind: "Bytes", search: "4A 5B", replace: "00" }, 2),
      choice<Act>({ op: "replaceNext", kind: "Utf8String", search: "hello", replace: "Hi", matchCase: false }, 2),
      choice<Act>({ op: "replaceAll", kind: "Bytes", search: "AA AA", replace: "11 22" }, 2),
      choice<Act>({ op: "replaceAll", kind: "Bytes", search: "4? 5?", replace: "00" }, 1),
      choice<Act>({ op: "clear" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.ui.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const prevBytes = w.state.bytes;
    const prevHasSelection = w.state.hasSelection;
    const prevSelectionStart = w.state.selectionStart;
    const prevSelectionLength = w.state.selectionLength;
    assert(snap.ok === true, "snapshot-ok");
    assert(snap.searchMatchOffsets.length === snap.searchMatchCount, "match-count-matches-offsets", JSON.stringify(snap.searchMatchOffsets));
    if (action.op === "reset") {
      assert(snap.bytes === INITIAL_HEX, "reset-bytes", snap.bytes);
      assert(snap.searchMatchCount === 0 && snap.activeSearchOffset === -1, "reset-clears-search", JSON.stringify(snap));
      assert(!snap.hasSelection && snap.selectionStart === 0 && snap.selectionLength === 0, "reset-clears-selection", JSON.stringify(snap));
      sync(w.state, snap);
      return;
    }
    if (action.op === "select") {
      assert(snap.bytes === prevBytes, "select-keeps-bytes", snap.bytes);
      if (action.length <= 0) {
        assert(!snap.hasSelection, "select-zero-clears-selection", JSON.stringify(snap));
        assert(snap.selectionStart === action.offset, "select-zero-caret", String(snap.selectionStart));
      } else {
        assert(snap.hasSelection, "select-sets-selection");
        assert(snap.selectionStart === action.offset && snap.selectionLength === action.length, "select-range", JSON.stringify(snap));
      }
      sync(w.state, snap);
      return;
    }
    if (action.op === "find") {
      assert(snap.bytes === prevBytes, "find-keeps-bytes", snap.bytes);
      const kind = action.kind;
      const matchCase = action.matchCase ?? false;
      const bigEndian = action.bigEndian ?? false;
      if (snap.lastSearchError !== "") {
        assert(snap.searchMatchCount === 0 && snap.activeSearchOffset === -1, "invalid-find-no-matches", snap.lastSearchError);
        assert(snap.hasSelection === prevHasSelection && snap.selectionStart === prevSelectionStart && snap.selectionLength === prevSelectionLength,
          "invalid-find-keeps-selection", JSON.stringify(snap));
      } else {
        assert(snap.searchKind === kind, "find-kind-echo", snap.searchKind + " != " + kind);
        assert(snap.searchMatchCase === matchCase, "find-matchcase-echo", String(snap.searchMatchCase));
        assert(snap.searchBigEndian === bigEndian, "find-bigendian-echo", String(snap.searchBigEndian));
        assert(snap.searchPatternBytes > 0, "find-pattern-bytes", String(snap.searchPatternBytes));
        if (snap.bytes === INITIAL_HEX) {
          if (kind === "Bytes" && action.search === "4? 5?")
            assert(snap.searchMatchCount === 2, "initial-wildcard-match-count", String(snap.searchMatchCount));
          else if (kind === "Utf8String" && action.search.toLowerCase() === "hello") {
            const expected = !action.matchCase || action.search === "HeLLo" ? 1 : 0;
            assert(snap.searchMatchCount === expected, "initial-utf8-match-count", String(snap.searchMatchCount));
          }
          else if (kind === "Utf16String" && action.search.toLowerCase() === "hi")
            assert(snap.searchMatchCount === 1, "initial-utf16-match-count", String(snap.searchMatchCount));
          else if ((kind === "UInt16" || kind === "Int16") && action.search.toLowerCase() === "0x1234")
            assert(snap.searchMatchCount === 1, "initial-u16-match-count", String(snap.searchMatchCount));
          else if (kind === "Int16" && action.search.toLowerCase() === "0x5678")
            assert(snap.searchMatchCount === 1, "initial-i16-match-count", String(snap.searchMatchCount));
        }
        const offsets: number[] = snap.searchMatchOffsets;
        const byteLen = snap.bytes.length / 2;
        assert(offsets.every(o => o >= 0 && o + snap.searchPatternBytes <= byteLen), "matches-in-bounds", JSON.stringify(offsets));
        if (snap.searchMatchCount === 0) {
          assert(snap.activeSearchOffset === -1, "no-matches-active-offset", String(snap.activeSearchOffset));
        } else {
          assert(snap.activeSearchOffset >= 0 && offsets.includes(snap.activeSearchOffset), "active-match-is-match", JSON.stringify(snap));
          assert(snap.hasSelection && snap.selectionStart === snap.activeSearchOffset && snap.selectionLength === snap.searchPatternBytes,
            "find-selects-match", JSON.stringify(snap));
          assert(snap.activeSearchMatchNumber >= 1, "active-match-number", String(snap.activeSearchMatchNumber));
        }
      }
      sync(w.state, snap);
      return;
    }
    if (action.op === "findSelected") {
      assert(snap.bytes === prevBytes, "find-selected-keeps-bytes", snap.bytes);
      if (prevSelectionLength === 0) {
        assert(!snap.hasSelection && snap.selectionStart === prevSelectionStart && snap.selectionLength === prevSelectionLength,
          "find-selected-no-selection-unchanged", JSON.stringify(snap));
      } else if (snap.lastSearchError === "" && snap.searchMatchCount > 0 && snap.activeSearchOffset >= 0) {
        assert(snap.searchMatchOffsets.includes(snap.activeSearchOffset), "find-selected-active-match", JSON.stringify(snap));
        assert(snap.hasSelection && snap.selectionStart === snap.activeSearchOffset && snap.selectionLength === snap.searchPatternBytes,
          "find-selected-selects-match", JSON.stringify(snap));
      }
      sync(w.state, snap);
      return;
    }
    if (action.op === "replaceNext") {
      if (snap.lastSearchError !== "") {
        assert(snap.bytes === prevBytes, "replace-next-error-keeps-bytes", snap.bytes);
        assert(!snap.lastReplaced, "replace-next-error-not-replaced");
      } else if (snap.lastReplaced) {
        assert(snap.bytes !== prevBytes, "replace-next-changes-bytes", snap.bytes);
        assert(snap.offset !== undefined && snap.offset >= 0, "replace-next-offset", String(snap.offset));
      } else {
        assert(snap.bytes === prevBytes, "replace-next-select-only-keeps-bytes", snap.bytes);
        if (snap.offset !== undefined && snap.offset >= 0) {
          assert(snap.hasSelection && snap.selectionStart === snap.offset && snap.selectionLength === snap.searchPatternBytes,
            "replace-next-selects-match", JSON.stringify(snap));
        } else {
          assert(snap.searchMatchCount === 0 && snap.activeSearchOffset === -1, "replace-next-no-match", JSON.stringify(snap));
        }
      }
      sync(w.state, snap);
      return;
    }
    if (action.op === "replaceAll") {
      if (snap.lastSearchError !== "") {
        assert(snap.bytes === prevBytes, "replace-all-error-keeps-bytes", snap.bytes);
        assert(snap.lastReplaceCount === 0, "replace-all-error-count", String(snap.lastReplaceCount));
      } else if (snap.lastReplaceCount > 0) {
        assert(snap.bytes !== prevBytes, "replace-all-changes-bytes", snap.bytes);
        if (prevBytes === INITIAL_HEX && action.kind === "Bytes" && action.search === "AA AA" && action.replace === "11 22") {
          assert(snap.lastReplaceCount === 4, "replace-all-non-overlapping-count", String(snap.lastReplaceCount));
          assert(snap.bytes.slice(8, 24) === "1122112211221122", "replace-all-non-overlapping-bytes", snap.bytes);
        }
        if (prevBytes === INITIAL_HEX && action.kind === "Bytes" && action.search === "4? 5?" && action.replace === "00") {
          assert(snap.lastReplaceCount === 2, "replace-all-wildcard-count", String(snap.lastReplaceCount));
          assert(snap.bytes.startsWith("0000") && snap.bytes.endsWith("0000"), "replace-all-wildcard-bytes", snap.bytes);
        }
      } else {
        assert(snap.bytes === prevBytes, "replace-all-zero-keeps-bytes", snap.bytes);
      }
      sync(w.state, snap);
      return;
    }
    if (action.op === "clear") {
      assert(snap.bytes === prevBytes, "clear-keeps-bytes", snap.bytes);
      assert(snap.searchMatchCount === 0 && snap.activeSearchOffset === -1 && snap.searchPatternBytes === 0, "clear-search-state", JSON.stringify(snap));
      sync(w.state, snap);
    }
  },
  check(w) {
    const snap = w.snapshots.ui;
    assert(snap.ok === true, "snapshot-ok");
    assert(snap.searchMatchOffsets.length === snap.searchMatchCount, "match-count-matches-offsets", JSON.stringify(snap.searchMatchOffsets));
    if (snap.activeSearchOffset >= 0)
      assert(snap.searchMatchOffsets.includes(snap.activeSearchOffset), "active-offset-in-matches", JSON.stringify(snap));
    if (snap.hasSelection && snap.searchPatternBytes > 0 && snap.selectionLength === snap.searchPatternBytes)
      assert(snap.selectionStart + snap.selectionLength <= snap.bytes.length / 2, "selection-in-bounds", JSON.stringify(snap));
    if (snap.searchMatchCount === 0 && snap.lastSearchError === "")
      assert(snap.activeSearchOffset === -1, "empty-search-active-offset", String(snap.activeSearchOffset));
  },
});
