import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { copyFileSync, mkdirSync, rmSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { getCliHarness, type CliHarness } from "./cli-harness.ts";

// Real CLI under test: classic GAC resolution, --no-gac/--user-gac, meta member token
// validation, and documented help surface through tests/DnSpy.Cli.TearHost.
const rootDir = fileURLToPath(new URL("../..", import.meta.url));
const sampleDll = join(rootDir, "samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.dll");
const workRoot = join("/tmp", "dnspy-tear-cli-gac-" + process.pid);
const gacRoot = join(workRoot, "gac");

type Act =
  | { op: "reset" }
  | { op: "gacMono" }
  | { op: "gacMscorlib" }
  | { op: "noGacMscorlib" }
  | { op: "noGacUserGac" }
  | { op: "help" }
  | { op: "invalidFieldToken" };

type Snap = {
  ok: boolean;
  op: string;
  exitCode: number;
  stdout: string;
  stderr: string;
};

interface State {
  lastOp: string;
}

const empty: Snap = { ok: true, op: "reset", exitCode: 0, stdout: "", stderr: "" };

function prepareFixture() {
  rmSync(workRoot, { recursive: true, force: true });
  const mono = join(gacRoot, "Fake.Legacy.Lib", "4.0.0.0__b77a5c561934e089");
  const v4 = join(gacRoot, "GAC_MSIL", "mscorlib", "v4.0_4.0.0.0__b77a5c561934e089");
  mkdirSync(mono, { recursive: true });
  mkdirSync(v4, { recursive: true });
  copyFileSync(sampleDll, join(mono, "Fake.Legacy.Lib.dll"));
  copyFileSync(sampleDll, join(v4, "mscorlib.dll"));
}

const cli = host<{ harness: CliHarness; last: Snap; bug?: string }, Act, Snap, Snap>({
  async open(ctx) {
    prepareFixture();
    return { harness: getCliHarness(), last: empty, bug: ctx.bug };
  },
  async act(app, action) {
    if (action.op === "reset") {
      prepareFixture();
      app.last = empty;
      return empty;
    }
    let args: string[];
    if (action.op === "gacMono") {
      args = ["decompile", "--user-gac", gacRoot, "--gac-file", "Fake.Legacy.Lib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", "--type", "DnSpy.SampleLibrary.TaskBoard", "--lang", "il", "--no-tokens"];
    } else if (action.op === "gacMscorlib") {
      args = ["decompile", "--user-gac", gacRoot, "--gac-file", "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", "--type", "DnSpy.SampleLibrary.TaskBoard", "--lang", "il", "--no-tokens"];
    } else if (action.op === "noGacMscorlib") {
      args = ["decompile", "--no-gac", "--gac-file", "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", "--type", "DnSpy.SampleLibrary.TaskBoard", "--lang", "il", "--no-tokens"];
    } else if (action.op === "noGacUserGac") {
      args = ["decompile", "--no-gac", "--user-gac", gacRoot, "--gac-file", "Fake.Legacy.Lib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", "--type", "DnSpy.SampleLibrary.TaskBoard", "--lang", "il", "--no-tokens"];
    } else if (action.op === "help") {
      args = ["--help"];
    } else {
      args = ["decompile", sampleDll, "--field", "DnSpy.SampleLibrary.WorkItem::0x04000010", "--no-tokens"];
    }
    if (app.bug === "ignore-user-gac" && (action.op === "gacMono" || action.op === "gacMscorlib" || action.op === "noGacUserGac")) {
      // Planted product bug: user GAC paths are ignored, so explicit --user-gac lookups fail.
      args = ["--gac-file", "Fake.Legacy.Lib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", "--type", "DnSpy.SampleLibrary.TaskBoard", "--lang", "il", "--no-tokens"];
      args.unshift("decompile", "--no-gac");
    }
    const run = await app.harness.run(args);
    const snap: Snap = { ok: run.exitCode === 0, op: action.op, exitCode: run.exitCode, stdout: run.stdout, stderr: run.stderr };
    app.last = snap;
    return snap;
  },
  async observe(app) {
    return app.last;
  },
});

function assertSnap(snap: Snap, op: string) {
  if (op === "gacMono" || op === "gacMscorlib" || op === "noGacUserGac") {
    assert(snap.exitCode === 0, "gac-exit-" + op, snap.stderr + snap.stdout.slice(0, 200));
    assert(snap.stdout.includes(".class") && snap.stdout.includes("DnSpy.SampleLibrary.TaskBoard"), "gac-decompiled-" + op, snap.stdout.slice(0, 300));
  } else if (op === "noGacMscorlib") {
    assert(snap.exitCode === 1, "no-gac-exit", String(snap.exitCode));
    assert(snap.stderr.includes("Could not resolve GAC file"), "no-gac-error", snap.stderr);
  } else if (op === "help") {
    assert(snap.exitCode === 0, "help-exit", snap.stderr);
    assert(snap.stdout.includes("--field"), "help-field", snap.stdout.slice(0, 500));
    assert(snap.stdout.includes("--property"), "help-property", snap.stdout.slice(0, 500));
    assert(snap.stdout.includes("--event"), "help-event", snap.stdout.slice(0, 500));
    assert(snap.stdout.includes("--gac-file"), "help-gac", snap.stdout.slice(0, 500));
    assert(snap.stdout.includes("Settings > MCP Server"), "help-mcp-page", snap.stdout.slice(0, 3000));
  } else if (op === "invalidFieldToken") {
    assert(snap.exitCode === 1, "invalid-field-exit", String(snap.exitCode));
    assert(snap.stderr.includes("No field with token 0x04000010"), "invalid-field-token", snap.stderr);
  }
}

export default test<Act, State, { cli: typeof cli }>({
  id: "cli-gac-options-token-help",
  bug: "ignore-user-gac",
  maxSteps: 9,
  hosts: { cli },
  state: () => ({ lastOp: "reset" }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "gacMono" }, 2),
      choice<Act>({ op: "gacMscorlib" }, 2),
      choice<Act>({ op: "noGacMscorlib" }, 2),
      choice<Act>({ op: "noGacUserGac" }, 2),
      choice<Act>({ op: "help" }, 1),
      choice<Act>({ op: "invalidFieldToken" }, 2),
    ];
  },
  act(w, action) {
    w.state.lastOp = action.op;
    w.hosts.cli.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assertSnap(snap, action.op);
  },
  check(w) {
    const snap = w.snapshots.cli as Snap | undefined;
    if (snap)
      assert(snap.op === "reset" || snap.exitCode === 0 || snap.exitCode === 1, "cli-snapshot", snap.op + ":" + snap.exitCode);
  },
});
