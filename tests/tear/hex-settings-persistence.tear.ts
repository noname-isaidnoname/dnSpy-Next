import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { getHarness, type Harness } from "./harness.ts";

// Real app under test: AppSettings hex editor options persisted/normalized via SettingsService
// (tests/DnSpy.App.TearHost).
type Act =
  | { op: "setBytesPerRow"; value: number }
  | { op: "setBytesPerRowIndex"; value: number }
  | { op: "setValueFormat"; value: string }
  | { op: "setOffsetFormat"; value: string }
  | { op: "setColorization"; value: boolean }
  | { op: "setColumnLines"; value: boolean }
  | { op: "setEncoding"; value: number }
  | { op: "setGroupSize"; value: number }
  | { op: "setBackgroundHex"; value: boolean }
  | { op: "normalize" }
  | { op: "save" }
  | { op: "reload" };

type Snap = {
  ok: boolean;
  hexBytesPerRow: number;
  hexBytesPerRowIndex: number;
  hexValueFormat: string;
  hexOffsetFormat: string;
  hexValueFormatIndex: number;
  hexOffsetFormatIndex: number;
  hexColorization: boolean;
  hexColumnLines: boolean;
  hexEncoding: number;
  hexGroupSize: number;
  backgroundApplyHex: boolean;
  lastLoadError?: string | null;
};

interface State {
  bytesPerRow: number;
  valueFormat: string;
  offsetFormat: string;
  colorization: boolean;
  columnLines: boolean;
  encoding: number;
  groupSize: number;
  backgroundHex: boolean;
  saved: Omit<State, "saved">;
}

const settings = host<{ harness: Harness }, Act, Snap, Snap>({
  async open() {
    const h = getHarness();
    const reply = await h.request({ op: "settingsReset" });
    if (!reply.ok) throw new Error("settings reset failed: " + JSON.stringify(reply));
    return { harness: h };
  },
  async act(app, action) {
    let reply: any;
    if (action.op === "setBytesPerRow") reply = await app.harness.request({ op: "settingsSet", field: "hexBytesPerRow", value: action.value });
    else if (action.op === "setBytesPerRowIndex") reply = await app.harness.request({ op: "settingsSet", field: "hexBytesPerRowIndex", value: action.value });
    else if (action.op === "setValueFormat") reply = await app.harness.request({ op: "settingsSet", field: "hexValueFormat", value: action.value });
    else if (action.op === "setOffsetFormat") reply = await app.harness.request({ op: "settingsSet", field: "hexOffsetFormat", value: action.value });
    else if (action.op === "setColorization") reply = await app.harness.request({ op: "settingsSet", field: "hexColorization", value: action.value });
    else if (action.op === "setColumnLines") reply = await app.harness.request({ op: "settingsSet", field: "hexColumnLines", value: action.value });
    else if (action.op === "setEncoding") reply = await app.harness.request({ op: "settingsSet", field: "hexEncoding", value: action.value });
    else if (action.op === "setGroupSize") reply = await app.harness.request({ op: "settingsSet", field: "hexGroupSize", value: action.value });
    else if (action.op === "setBackgroundHex") reply = await app.harness.request({ op: "settingsSet", field: "backgroundApplyHex", value: action.value });
    else if (action.op === "normalize") reply = await app.harness.request({ op: "settingsNormalize" });
    else if (action.op === "save") reply = await app.harness.request({ op: "settingsSave" });
    else reply = await app.harness.request({ op: "settingsReload" });
    if (!reply.ok) throw new Error("settings action failed: " + JSON.stringify(reply));
    return reply as Snap;
  },
  observe: async (app) => (await app.harness.request({ op: "settingsSnapshot" })) as Snap,
});

function defaults(): State {
  const base = {
    bytesPerRow: 16,
    valueFormat: "HexByte",
    offsetFormat: "Hex",
    colorization: true,
    columnLines: true,
    encoding: 65001,
    groupSize: 8,
    backgroundHex: false,
  };
  return { ...base, saved: { ...base } };
}

export default test<Act, State, { settings: typeof settings }>({
  id: "hex-settings-persistence",
  maxSteps: 10,
  hosts: { settings },
  state: () => defaults(),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "setBytesPerRow", value: 48 }, 2),
      choice<Act>({ op: "setBytesPerRow", value: 64 }, 2),
      choice<Act>({ op: "setBytesPerRow", value: 17 }, 1),
      choice<Act>({ op: "setBytesPerRowIndex", value: 1 }, 1),
      choice<Act>({ op: "setBytesPerRowIndex", value: 4 }, 1),
      choice<Act>({ op: "setValueFormat", value: "HexUInt32" }, 2),
      choice<Act>({ op: "setValueFormat", value: "DecimalInt64BigEndian" }, 1),
      choice<Act>({ op: "setValueFormat", value: "bogus" }, 1),
      choice<Act>({ op: "setOffsetFormat", value: "HexCSharp" }, 2),
      choice<Act>({ op: "setOffsetFormat", value: "HexAssembly" }, 1),
      choice<Act>({ op: "setColorization", value: false }, 1),
      choice<Act>({ op: "setColorization", value: true }, 1),
      choice<Act>({ op: "setColumnLines", value: false }, 1),
      choice<Act>({ op: "setColumnLines", value: true }, 1),
      choice<Act>({ op: "setEncoding", value: 1200 }, 1),
      choice<Act>({ op: "setEncoding", value: 65001 }, 1),
      choice<Act>({ op: "setGroupSize", value: 16 }, 2),
      choice<Act>({ op: "setGroupSize", value: 0 }, 1),
      choice<Act>({ op: "setBackgroundHex", value: true }, 1),
      choice<Act>({ op: "setBackgroundHex", value: false }, 1),
      choice<Act>({ op: "normalize" }, 2),
      choice<Act>({ op: "save" }, 2),
      choice<Act>({ op: "reload" }, 2),
    ];
  },
  act(w, action) {
    w.hosts.settings.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    const n = w.state;
    if (action.op === "setBytesPerRow") {
      n.bytesPerRow = action.value;
      assert(snap.hexBytesPerRow === action.value, "bytes-per-row-set", `${snap.hexBytesPerRow} expected ${action.value}`);
      assert(snap.hexBytesPerRowIndex >= 0 && snap.hexBytesPerRowIndex <= 5, "bytes-per-row-index", String(snap.hexBytesPerRowIndex));
    } else if (action.op === "setBytesPerRowIndex") {
      const map: Record<number, number> = { 0: 0, 1: 8, 2: 16, 3: 32, 4: 48, 5: 64 };
      n.bytesPerRow = map[action.value] ?? 16;
      assert(snap.hexBytesPerRow === n.bytesPerRow, "bytes-per-row-index-set", `${snap.hexBytesPerRow} expected ${n.bytesPerRow}`);
    } else if (action.op === "setValueFormat") {
      const idx = snap.hexValueFormatIndex;
      assert(idx >= 0 && idx < 33, "value-format-index-in-range", String(idx));
      if (action.value === "bogus") assert(snap.hexValueFormatIndex === 0, "bogus-value-normalizes-in-index", snap.hexValueFormat);
      else { n.valueFormat = action.value; assert(snap.hexValueFormat === action.value, "value-format-set", snap.hexValueFormat); }
    } else if (action.op === "setOffsetFormat") {
      n.offsetFormat = action.value;
      assert(snap.hexOffsetFormat === action.value, "offset-format-set", snap.hexOffsetFormat);
      assert(snap.hexOffsetFormatIndex >= 0 && snap.hexOffsetFormatIndex < 5, "offset-format-index", String(snap.hexOffsetFormatIndex));
    } else if (action.op === "setColorization") {
      n.colorization = action.value;
      assert(snap.hexColorization === action.value, "colorization-set", String(snap.hexColorization));
    } else if (action.op === "setColumnLines") {
      n.columnLines = action.value;
      assert(snap.hexColumnLines === action.value, "column-lines-set", String(snap.hexColumnLines));
    } else if (action.op === "setEncoding") {
      n.encoding = action.value;
      assert(snap.hexEncoding === action.value, "encoding-set", String(snap.hexEncoding));
    } else if (action.op === "setGroupSize") {
      n.groupSize = action.value;
      assert(snap.hexGroupSize === action.value, "group-size-set", `${snap.hexGroupSize} expected ${action.value}`);
    } else if (action.op === "setBackgroundHex") {
      n.backgroundHex = action.value;
      assert(snap.backgroundApplyHex === action.value, "background-hex-set", String(snap.backgroundApplyHex));
    } else if (action.op === "normalize") {
      assert([16, 48, 64].includes(snap.hexBytesPerRow) || snap.hexBytesPerRow === 0 || snap.hexBytesPerRow === 8 || snap.hexBytesPerRow === 32, "normalized-bytes-per-row", String(snap.hexBytesPerRow));
      assert(snap.hexGroupSize >= 1 && snap.hexGroupSize <= 1024, "normalized-group-size", String(snap.hexGroupSize));
      assert(snap.hexValueFormatIndex >= 0 && snap.hexValueFormatIndex < 33, "normalized-value-format", snap.hexValueFormat);
      assert(snap.hexOffsetFormatIndex >= 0 && snap.hexOffsetFormatIndex < 5, "normalized-offset-format", snap.hexOffsetFormat);
      assert(snap.hexEncoding > 0, "normalized-encoding", String(snap.hexEncoding));
      n.bytesPerRow = snap.hexBytesPerRow;
      n.valueFormat = snap.hexValueFormat;
      n.offsetFormat = snap.hexOffsetFormat;
      n.groupSize = snap.hexGroupSize;
      n.encoding = snap.hexEncoding;
    } else if (action.op === "save") {
      n.saved = {
        bytesPerRow: snap.hexBytesPerRow,
        valueFormat: snap.hexValueFormat,
        offsetFormat: snap.hexOffsetFormat,
        colorization: snap.hexColorization,
        columnLines: snap.hexColumnLines,
        encoding: snap.hexEncoding,
        groupSize: snap.hexGroupSize,
        backgroundHex: snap.backgroundApplyHex,
      };
    } else if (action.op === "reload") {
      assert(snap.lastLoadError === null || snap.lastLoadError === undefined, "reload-no-error", String(snap.lastLoadError));
      assert(snap.hexBytesPerRow === n.saved.bytesPerRow, "reload-bytes-per-row", `${snap.hexBytesPerRow} != ${n.saved.bytesPerRow}`);
      assert(snap.hexValueFormat === n.saved.valueFormat, "reload-value-format", `${snap.hexValueFormat} != ${n.saved.valueFormat}`);
      assert(snap.hexOffsetFormat === n.saved.offsetFormat, "reload-offset-format", `${snap.hexOffsetFormat} != ${n.saved.offsetFormat}`);
      assert(snap.hexColorization === n.saved.colorization, "reload-colorization", String(snap.hexColorization));
      assert(snap.hexColumnLines === n.saved.columnLines, "reload-column-lines", String(snap.hexColumnLines));
      assert(snap.hexEncoding === n.saved.encoding, "reload-encoding", String(snap.hexEncoding));
      assert(snap.hexGroupSize === n.saved.groupSize, "reload-group-size", String(snap.hexGroupSize));
      assert(snap.backgroundApplyHex === n.saved.backgroundHex, "reload-background-hex", String(snap.backgroundApplyHex));
      n.bytesPerRow = snap.hexBytesPerRow;
      n.valueFormat = snap.hexValueFormat;
      n.offsetFormat = snap.hexOffsetFormat;
      n.colorization = snap.hexColorization;
      n.columnLines = snap.hexColumnLines;
      n.encoding = snap.hexEncoding;
      n.groupSize = snap.hexGroupSize;
      n.backgroundHex = snap.backgroundApplyHex;
    }
  },
  check(w) {
    const snap = w.snapshots.settings;
    assert(snap.hexValueFormatIndex >= 0 && snap.hexValueFormatIndex < 33, "value-format-index-valid", String(snap.hexValueFormatIndex));
    assert(snap.hexOffsetFormatIndex >= 0 && snap.hexOffsetFormatIndex < 5, "offset-format-index-valid", String(snap.hexOffsetFormatIndex));
    w.collect(snap.hexColorization ? "colorized" : "plain");
  },
});
