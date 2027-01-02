import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: HexView command surface/state driven through tests/DnSpy.App.TearHost
// (selection, show-only/all filtering, clear-vs-delete, formats/options, keyboard copy/paste).
const INITIAL_HEX = Array.from({ length: 96 }, (_, i) => (i + 1).toString(16).toUpperCase().padStart(2, "0")).join("");

type Act =
  | { op: "select"; offset: number; length: number }
  | { op: "showOnly" }
  | { op: "showAll" }
  | { op: "clear" }
  | { op: "key"; key: string; ctrl?: boolean; shift?: boolean; alt?: boolean }
  | { op: "set"; name: string; value: string | number | boolean }
  | { op: "setClipboard"; text: string }
  | { op: "paste"; format: string }
  | { op: "chordExpire" }
  | { op: "expiredChord"; chord: "K" | "E"; key: string };

type Snap = {
  ok: boolean;
  bytes: string;
  caret: number;
  hasSelection: boolean;
  selectionStart: number;
  selectionEnd: number;
  selectionLength: number;
  isFiltered: boolean;
  filterStart: number;
  filterEnd: number;
  relative: boolean;
  base: number;
  valueFormat: string;
  offsetFormat: string;
  bytesPerRow: number;
  effectiveBytesPerRow: number;
  groupSize: number;
  lowerCase: boolean;
  offsetLowerCase: boolean;
  colorization: boolean;
  showOffset: boolean;
  showValues: boolean;
  showAscii: boolean;
  columnLines: boolean;
  encoding: number;
  dirty: boolean;
  isWaitingForChord: boolean;
  clipboard: string;
  lastStatus: string;
  commands: string[];
  pasted?: boolean;
};

interface State {
  relative: boolean;
  filtered: boolean;
  clipboard: string;
  colorization: boolean;
  showOffset: boolean;
  showValues: boolean;
  showAscii: boolean;
  columnLines: boolean;
  encoding: number;
  lowerCase: boolean;
  offsetLowerCase: boolean;
  valueFormat: string;
  groupSize: number;
  waiting: boolean;
  expired: boolean;
  byteLen: number;
  commandsCount: number;
}

const hex = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "hvReset", hex: INITIAL_HEX });
    if (!reply.ok) throw new Error("hex view reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "select") reply = await app.harness.request({ op: "hvSelect", offset: action.offset, length: action.length });
    else if (action.op === "showOnly") reply = await app.harness.request({ op: "hvShowOnly" });
    else if (action.op === "showAll") reply = await app.harness.request({ op: "hvShowAll" });
    else if (action.op === "clear") reply = await app.harness.request({ op: "hvClear" });
    else if (action.op === "key") reply = await app.harness.request({ op: "hvKey", key: action.key, ctrl: action.ctrl ?? false, shift: action.shift ?? false, alt: action.alt ?? false });
    else if (action.op === "set") reply = await app.harness.request({ op: "hvSet", name: action.name, value: action.value });
    else if (action.op === "setClipboard") reply = await app.harness.request({ op: "hvSetClipboard", text: action.text });
    else if (action.op === "chordExpire") reply = await app.harness.request({ op: "hvChordExpire" });
    else if (action.op === "expiredChord") {
      await app.harness.request({ op: "hvSetClipboard", text: "Hi" });
      await app.harness.request({ op: "hvKey", key: action.chord, ctrl: true, shift: false, alt: false });
      await app.harness.request({ op: "hvChordExpire" });
      reply = await app.harness.request({ op: "hvKey", key: action.key, ctrl: false, shift: false, alt: false });
    }
    else reply = await app.harness.request({ op: "hvPaste", format: action.format });
    if (!reply.ok) throw new Error("hex view action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "hvSnapshot" })) as Snap,
});

export default test<Act, State, { hex: typeof hex }>({
  id: "hex-editor-command-surface",
  maxSteps: 10,
  hosts: { hex },
  state: () => ({
    relative: false,
    filtered: false,
    clipboard: "",
    colorization: true,
    showOffset: true,
    showValues: true,
    showAscii: true,
    columnLines: true,
    encoding: 65001,
    lowerCase: false,
    offsetLowerCase: false,
    valueFormat: "HexByte",
    groupSize: 8,
    waiting: false,
    expired: false,
    byteLen: INITIAL_HEX.length / 2,
    commandsCount: 0,
  }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "select", offset: 8, length: 4 }, 2),
      choice<Act>({ op: "select", offset: 0, length: 3 }, 2),
      choice<Act>({ op: "select", offset: 32, length: 0 }, 1),
      choice<Act>({ op: "showOnly" }, 2),
      choice<Act>({ op: "showAll" }, 2),
      choice<Act>({ op: "clear" }, 2),
      choice<Act>({ op: "key", key: "R", ctrl: true }, 2),
      choice<Act>({ op: "key", key: "D", ctrl: true }, 1),
      choice<Act>({ op: "key", key: "D", ctrl: true, shift: true }, 1),
      choice<Act>({ op: "key", key: "G", ctrl: true }, 1),
      choice<Act>({ op: "key", key: "M", ctrl: true }, 1),
      choice<Act>({ op: "key", key: "L", ctrl: true }, 1),
      choice<Act>({ op: "key", key: "S", ctrl: true, alt: true }, 1),
      choice<Act>({ op: "key", key: "H", ctrl: true, shift: true }, 2),
      choice<Act>({ op: "key", key: "C", ctrl: true, shift: true }, 1),
      choice<Act>({ op: "key", key: "O", ctrl: true, alt: true }, 1),
      choice<Act>({ op: "key", key: "Delete" }, 2),
      choice<Act>({ op: "key", key: "K", ctrl: true }, 3),
      choice<Act>({ op: "key", key: "E", ctrl: true }, 3),
      choice<Act>({ op: "chordExpire" }, 4),
      choice<Act>({ op: "key", key: "8" }, 2),
      choice<Act>({ op: "key", key: "U" }, 2),
      choice<Act>({ op: "key", key: "F" }, 2),
      choice<Act>({ op: "key", key: "N" }, 2),
      choice<Act>({ op: "key", key: "S" }, 2),
      choice<Act>({ op: "expiredChord", chord: "K", key: "8" }, 3),
      choice<Act>({ op: "expiredChord", chord: "K", key: "U" }, 3),
      choice<Act>({ op: "expiredChord", chord: "E", key: "F" }, 3),
      choice<Act>({ op: "expiredChord", chord: "E", key: "N" }, 3),
      choice<Act>({ op: "expiredChord", chord: "E", key: "S" }, 3),
      choice<Act>({ op: "set", name: "valueFormat", value: "HexUInt32" }, 1),
      choice<Act>({ op: "set", name: "bytesPerRow", value: 48 }, 1),
      choice<Act>({ op: "set", name: "bytesPerRow", value: 64 }, 1),
      choice<Act>({ op: "set", name: "bytesPerRow", value: 0 }, 1),
      choice<Act>({ op: "set", name: "bytesPerRow", value: 16 }, 1),
      choice<Act>({ op: "set", name: "groupSize", value: 16 }, 1),
      choice<Act>({ op: "set", name: "colorization", value: false }, 1),
      choice<Act>({ op: "set", name: "colorization", value: true }, 1),
      choice<Act>({ op: "set", name: "showOffset", value: false }, 1),
      choice<Act>({ op: "set", name: "showOffset", value: true }, 1),
      choice<Act>({ op: "set", name: "showValues", value: false }, 1),
      choice<Act>({ op: "set", name: "showValues", value: true }, 1),
      choice<Act>({ op: "set", name: "showAscii", value: false }, 1),
      choice<Act>({ op: "set", name: "showAscii", value: true }, 1),
      choice<Act>({ op: "set", name: "columnLines", value: false }, 1),
      choice<Act>({ op: "set", name: "columnLines", value: true }, 1),
      choice<Act>({ op: "set", name: "encoding", value: 1200 }, 1),
      choice<Act>({ op: "set", name: "encoding", value: 65001 }, 1),
      choice<Act>({ op: "set", name: "lowerCase", value: true }, 1),
      choice<Act>({ op: "set", name: "lowerCase", value: false }, 1),
      choice<Act>({ op: "set", name: "offsetLowerCase", value: true }, 1),
      choice<Act>({ op: "set", name: "offsetLowerCase", value: false }, 1),
      choice<Act>({ op: "setClipboard", text: "Hi" }, 1),
      choice<Act>({ op: "paste", format: "Utf8String" }, 1),
      choice<Act>({ op: "paste", format: "Utf8String7BitEncodedLengthPrefix" }, 1),
      choice<Act>({ op: "paste", format: "UnicodeString" }, 1),
      choice<Act>({ op: "paste", format: "Blob" }, 1),
    ];
  },
  act(w, action) {
    w.hosts.hex.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const prevWaiting = w.state.waiting;
    const prevExpired = w.state.expired;
    const prevByteLen = w.state.byteLen;
    const prevCommands = w.state.commandsCount;
    const isPrefix = action.op === "key" && action.ctrl && !action.shift && !action.alt && (action.key.toUpperCase() === "K" || action.key.toUpperCase() === "E");
    if (action.op === "chordExpire") {
      if (prevWaiting) assert(snap.isWaitingForChord === true, "chord-expire-keeps-pending-until-next-key", "waiting=" + snap.isWaitingForChord);
      w.state.expired = true;
      return;
    }
    if (action.op === "expiredChord") {
      assert(snap.isWaitingForChord === false, "expired-chord-cleared", "waiting=" + snap.isWaitingForChord);
      const k = action.key.toUpperCase();
      if (k === "8" || k === "U") assert(snap.bytes.length === prevByteLen * 2, "expired-chord-no-paste", "len=" + snap.bytes.length + " was=" + prevByteLen * 2);
      if (k === "F" || k === "N" || k === "S") assert(snap.commands.length === prevCommands, "expired-chord-no-select", JSON.stringify(snap.commands));
      w.state.clipboard = snap.clipboard;
      w.state.waiting = false;
      w.state.expired = false;
      w.state.byteLen = snap.bytes.length / 2;
      w.state.commandsCount = snap.commands.length;
      return;
    }
    if (isPrefix) {
      assert(snap.isWaitingForChord === true, "chord-prefix-arms", "waiting=" + snap.isWaitingForChord);
      w.state.expired = false;
    }
    if (action.op === "key" && prevWaiting && prevExpired && !isPrefix) {
      assert(snap.isWaitingForChord === false, "expired-chord-cleared-on-next-key", "waiting=" + snap.isWaitingForChord);
      const k = action.key.toUpperCase();
      if (!action.ctrl && !action.shift && !action.alt) {
        if (k === "8" || k === "U") assert(snap.bytes.length === prevByteLen * 2, "expired-paste-chord-no-paste", "len=" + snap.bytes.length + " was=" + prevByteLen * 2);
        if (k === "F" || k === "N" || k === "S") assert(snap.commands.length === prevCommands, "expired-select-chord-no-command", JSON.stringify(snap.commands));
      }
    }
    if (action.op === "showOnly") {
      assert(snap.isFiltered === snap.hasSelection, "show-only-filters-selection", `filtered=${snap.isFiltered} hasSelection=${snap.hasSelection}`);
      if (snap.hasSelection) {
        assert(snap.filterStart === snap.selectionStart, "filter-start-is-selection", `${snap.filterStart} != ${snap.selectionStart}`);
        assert(snap.filterEnd === snap.selectionEnd + 1, "filter-end-is-selection", `${snap.filterEnd} != ${snap.selectionEnd + 1}`);
      }
      w.state.filtered = snap.isFiltered;
    } else if (action.op === "showAll") {
      assert(!snap.isFiltered, "show-all-clears-filter", "IsFiltered still true");
      w.state.filtered = false;
    } else if (action.op === "key" && action.ctrl && !action.shift && !action.alt && action.key.toUpperCase() === "R") {
      assert(snap.relative !== w.state.relative, "ctrl-r-toggles-relative", `relative=${snap.relative} was ${w.state.relative}`);
      w.state.relative = snap.relative;
    } else if (action.op === "key" && action.ctrl && !action.shift && !action.alt && action.key.toUpperCase() === "G") {
      assert(snap.commands.includes("GoToPosition"), "ctrl-g-dispatches-command", JSON.stringify(snap.commands));
    } else if (action.op === "key" && action.ctrl && !action.shift && !action.alt && action.key.toUpperCase() === "M") {
      assert(snap.commands.includes("GoToMetadata"), "ctrl-m-dispatches-command", JSON.stringify(snap.commands));
    } else if (action.op === "key" && action.ctrl && !action.shift && !action.alt && action.key.toUpperCase() === "L") {
      assert(snap.commands.includes("Select"), "ctrl-l-dispatches-command", JSON.stringify(snap.commands));
    } else if (action.op === "key" && action.ctrl && action.alt && action.key.toUpperCase() === "S") {
      assert(snap.commands.includes("SaveSelection"), "ctrl-alt-s-dispatches-command", JSON.stringify(snap.commands));
    } else if (action.op === "key" && action.ctrl && !action.shift && !action.alt && action.key.toUpperCase() === "D") {
      if (snap.hasSelection) {
        assert(snap.isFiltered === true, "ctrl-d-filters-selection", "isFiltered=false");
        assert(snap.filterStart === snap.selectionStart && snap.filterEnd === snap.selectionEnd + 1, "ctrl-d-filter-bounds", `${snap.filterStart}..${snap.filterEnd}`);
        w.state.filtered = true;
      }
    } else if (action.op === "key" && action.ctrl && action.shift && !action.alt && action.key.toUpperCase() === "D") {
      assert(snap.isFiltered === false, "ctrl-shift-d-shows-all", "isFiltered=true");
      w.state.filtered = false;
    } else if (action.op === "key" && action.ctrl && action.shift && action.key.toUpperCase() === "H") {
      if (snap.hasSelection) {
        assert(snap.clipboard.startsWith("new byte[] { 0x"), "copy-csharp-array", snap.clipboard);
        w.state.clipboard = snap.clipboard;
      }
    } else if (action.op === "key" && action.ctrl && action.shift && action.key.toUpperCase() === "C") {
      if (snap.hasSelection) {
        assert(snap.clipboard.length > 0, "copy-text-nonempty", snap.clipboard);
        w.state.clipboard = snap.clipboard;
      }
    } else if (action.op === "key" && action.ctrl && action.alt && action.key.toUpperCase() === "O") {
      assert(snap.clipboard.startsWith("0x") || snap.clipboard.endsWith("h") || snap.clipboard.startsWith("&H"), "copy-offset-format", snap.clipboard);
      w.state.clipboard = snap.clipboard;
    } else if (action.op === "set") {
      if (action.name === "valueFormat") {
        assert(snap.valueFormat === String(action.value), "value-format-set", snap.valueFormat);
        w.state.valueFormat = snap.valueFormat;
      } else if (action.name === "bytesPerRow") {
        assert(snap.bytesPerRow === Number(action.value), "bytes-per-row-set", String(snap.bytesPerRow));
        if (Number(action.value) === 0) assert(snap.effectiveBytesPerRow > 0, "fit-to-width-effective", String(snap.effectiveBytesPerRow));
        else assert(snap.effectiveBytesPerRow % 4 === 0 || snap.valueFormat !== "HexUInt32", "effective-bytes-aligned", String(snap.effectiveBytesPerRow));
      } else if (action.name === "groupSize") {
        assert(snap.groupSize === Number(action.value), "group-size-set", String(snap.groupSize));
        w.state.groupSize = snap.groupSize;
      } else if (action.name === "colorization") {
        assert(snap.colorization === action.value, "colorization-set", String(snap.colorization));
        w.state.colorization = snap.colorization;
      } else if (action.name === "showOffset") {
        assert(snap.showOffset === action.value, "show-offset-set", String(snap.showOffset));
        w.state.showOffset = snap.showOffset;
      } else if (action.name === "showValues") {
        assert(snap.showValues === action.value, "show-values-set", String(snap.showValues));
        w.state.showValues = snap.showValues;
      } else if (action.name === "showAscii") {
        assert(snap.showAscii === action.value, "show-ascii-set", String(snap.showAscii));
        w.state.showAscii = snap.showAscii;
      } else if (action.name === "columnLines") {
        assert(snap.columnLines === action.value, "column-lines-set", String(snap.columnLines));
        w.state.columnLines = snap.columnLines;
      } else if (action.name === "encoding") {
        assert(snap.encoding === Number(action.value), "encoding-set", String(snap.encoding));
        w.state.encoding = snap.encoding;
      } else if (action.name === "lowerCase") {
        assert(snap.lowerCase === action.value, "lower-case-set", String(snap.lowerCase));
        w.state.lowerCase = snap.lowerCase;
      } else if (action.name === "offsetLowerCase") {
        assert(snap.offsetLowerCase === action.value, "offset-lower-set", String(snap.offsetLowerCase));
        w.state.offsetLowerCase = snap.offsetLowerCase;
      }
    } else if (action.op === "setClipboard") {
      assert(snap.clipboard === action.text, "clipboard-set", snap.clipboard);
      w.state.clipboard = action.text;
    } else if (action.op === "paste") {
      const clip = w.state.clipboard;
      const allowEmpty = action.format === "Utf8String7BitEncodedLengthPrefix" || action.format === "Blob";
      if (!clip)
        assert(snap.pasted === allowEmpty, "paste-empty-clipboard", `format=${action.format} pasted=${snap.pasted}`);
      else {
        assert(snap.pasted === true, "paste-succeeds", `format=${action.format}`);
        if (clip === "Hi") {
          if (action.format === "Utf8String7BitEncodedLengthPrefix")
            assert(snap.bytes.includes("024869"), "paste-utf8-7bit-prefix", snap.bytes.slice(0, 80));
          else if (action.format === "UnicodeString")
            assert(snap.bytes.includes("48006900"), "paste-unicode", snap.bytes.slice(0, 80));
          else if (action.format === "Utf8String")
            assert(snap.bytes.includes("4869"), "paste-utf8", snap.bytes.slice(0, 80));
          else if (action.format === "Blob")
            assert(snap.bytes.includes("024869"), "paste-blob-compressed-prefix", snap.bytes.slice(0, 80));
        }
      }
      w.state.clipboard = snap.clipboard;
    } else if (action.op === "key" && action.key === "Delete") {
      assert(snap.bytes.length === INITIAL_HEX.length, "delete-clears-not-shifts", `${snap.bytes.length}`);
    } else if (action.op === "clear") {
      assert(snap.bytes.length === INITIAL_HEX.length, "clear-preserves-length", `${snap.bytes.length}`);
    } else if (action.op === "select") {
      if (action.length > 0)
        assert(snap.hasSelection && snap.selectionLength === action.length, "select-range", `has=${snap.hasSelection} len=${snap.selectionLength}`);
    }
    w.state.waiting = snap.isWaitingForChord;
    if (!snap.isWaitingForChord) w.state.expired = false;
    w.state.byteLen = snap.bytes.length / 2;
    w.state.commandsCount = snap.commands.length;
  },
  check(w) {
    const snap = w.snapshots.hex;
    assert(snap.relative === w.state.relative, "relative-matches-oracle", `relative=${snap.relative}`);
    assert(snap.isFiltered === w.state.filtered, "filter-matches-oracle", `filtered=${snap.isFiltered}`);
    assert(snap.dirty === (snap.bytes !== INITIAL_HEX), "dirty-tracks-edits", `dirty=${snap.dirty}`);
    assert(snap.caret >= 0 && snap.caret < Math.max(1, snap.bytes.length / 2), "caret-in-range", `caret=${snap.caret}`);
    w.collect(snap.isFiltered ? "filtered" : "full");
  },
});
