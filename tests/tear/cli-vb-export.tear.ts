import { assert, choice, host, test, type Choice } from "@anomaly/tear/mbt";
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { getCliHarness, type CliHarness } from "./cli-harness.ts";

// Real CLI under test: dnspy-cli decompile/export option and Visual Basic parity through
// tests/DnSpy.Cli.TearHost, which invokes DnSpy.Cli.Program.Main in-process.
const rootDir = fileURLToPath(new URL("../..", import.meta.url));
const sampleDll = join(rootDir, "samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.dll");
const workRoot = join("/tmp", "dnspy-tear-cli-" + process.pid);

type Act =
  | { op: "reset" }
  | { op: "decompileSpaces" }
  | { op: "decompileHexVb" }
  | { op: "exportVb" }
  | { op: "exportVbTokens" };
type Snap = {
  ok: boolean;
  op: string;
  exitCode: number;
  stdout: string;
  stderr: string;
  files: string[];
  relativeFiles: string[];
  reportedFileCount: number;
  taskBoardText: string;
  extensionsText: string;
  projectText: string;
};
interface State {
  lastOp: string;
}

function listFiles(dir: string): string[] {
  if (!existsSync(dir)) return [];
  const out: string[] = [];
  const walk = (current: string): void => {
    for (const entry of readdirSync(current)) {
      const full = join(current, entry);
      if (statSync(full).isDirectory()) walk(full);
      else out.push(full);
    }
  };
  walk(dir);
  return out.sort();
}

function findFile(files: string[], name: string): string {
  const hit = files.find((f) => f.endsWith("/" + name));
  return hit && existsSync(hit) ? readFileSync(hit, "utf8") : "";
}

const empty: Snap = { ok: true, op: "reset", exitCode: 0, stdout: "", stderr: "", files: [], relativeFiles: [], reportedFileCount: 0, taskBoardText: "", extensionsText: "", projectText: "" };

const cli = host<{ harness: CliHarness; last: Snap }, Act, Snap, Snap>({
  async open() {
    rmSync(workRoot, { recursive: true, force: true });
    mkdirSync(workRoot, { recursive: true });
    return { harness: getCliHarness(), last: empty };
  },
  async act(app, action) {
    if (action.op === "reset") {
      rmSync(workRoot, { recursive: true, force: true });
      mkdirSync(workRoot, { recursive: true });
      return empty;
    }
    let args: string[];
    let dir = workRoot;
    if (action.op === "decompileSpaces") {
      args = ["decompile", sampleDll, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--spaces", "2"];
    } else if (action.op === "decompileHexVb") {
      args = ["decompile", sampleDll, "--type", "DnSpy.SampleLibrary.TaskBoard", "-l", "Visual Basic", "--no-tokens", "--spaces", "2", "--hex"];
    } else if (action.op === "exportVb") {
      dir = join(workRoot, "vb");
      args = ["export", sampleDll, "-o", dir, "--sdk-project", "--no-sln", "--no-resources", "-l", "vb", "--spaces", "2", "--threads", "2", "--no-tokens"];
    } else {
      dir = join(workRoot, "vb-tokens");
      args = ["export", sampleDll, "-o", dir, "--sdk-project", "--no-sln", "--no-resources", "-l", "Visual Basic", "--tokens"];
    }
    const run = await app.harness.run(args);
    const fullFiles = listFiles(dir);
    const relativeFiles = fullFiles.map((f) => relative(dir, f).replaceAll("\\", "/")).sort();
    const countMatch = /\((\d+) files\)/.exec(run.stdout);
    const snap: Snap = {
      ok: run.exitCode === 0,
      op: action.op,
      exitCode: run.exitCode,
      stdout: run.stdout.replaceAll(workRoot, "<work>"),
      stderr: run.stderr.replaceAll(workRoot, "<work>"),
      files: relativeFiles,
      relativeFiles,
      reportedFileCount: countMatch ? Number(countMatch[1]) : -1,
      taskBoardText: findFile(fullFiles, "TaskBoard.vb"),
      extensionsText: findFile(fullFiles, "TaskBoardExtensions.vb"),
      projectText: findFile(fullFiles, "DnSpy.SampleLibrary.vbproj").replace(/<ProjectGuid>[^<]*<\/ProjectGuid>/g, "<ProjectGuid />"),
    };
    app.last = snap;
    return snap;
  },
  async observe(app) {
    return app.last;
  },
});

function assertSnap(snap: Snap, op: string) {
  if (op === "decompileSpaces") {
    assert(snap.exitCode === 0, "decompile-spaces-exit", snap.stderr);
    assert(snap.stdout.includes("\n  public TaskBoard(ITaskRepository repository)"), "decompile-spaces-2", snap.stdout.slice(0, 300));
    assert(!snap.stdout.includes("Token: 0x"), "decompile-no-tokens", "token comment present");
  } else if (op === "decompileHexVb") {
    assert(snap.exitCode === 0, "decompile-vb-exit", snap.stderr);
    assert(snap.stdout.includes("    Public Async Function BuildReportAsync"), "decompile-vb-2spaces", snap.stdout.slice(0, 300));
    assert(snap.stdout.includes("&H64"), "decompile-vb-hex", "missing hex literal");
    assert(!snap.stdout.includes("Token: 0x"), "decompile-vb-no-tokens", "token comment present");
  } else if (op === "exportVb") {
    assert(snap.exitCode === 0, "export-vb-exit", snap.stderr);
    assert(snap.files.some((f) => f.endsWith(".vbproj")), "export-vb-project", JSON.stringify(snap.files));
    assert(snap.taskBoardText.includes("Public NotInheritable Class TaskBoard"), "export-vb-type", snap.taskBoardText.slice(0, 200));
    assert(snap.taskBoardText.includes("\n    Public Sub New"), "export-vb-spaces", snap.taskBoardText.slice(0, 300));
    assert(snap.extensionsText.includes("System.Linq.Enumerable.GroupBy"), "export-vb-query", snap.extensionsText.slice(0, 500));
    assert(!snap.taskBoardText.includes("Token: 0x"), "export-vb-no-tokens", "token comment present");
    assert(snap.projectText.includes("<OptionStrict>On</OptionStrict>"), "export-vb-option-strict", snap.projectText);
    assert(!snap.files.some((f) => f.endsWith(".cs")), "export-vb-no-cs", JSON.stringify(snap.files));
    assert(snap.relativeFiles.every((f) => f.startsWith("DnSpy.SampleLibrary/")), "export-vb-single-tree", JSON.stringify(snap.relativeFiles));
    assert(snap.relativeFiles.filter((f) => f.endsWith("TaskBoard.vb")).length === 1, "export-vb-no-duplicate-files", JSON.stringify(snap.relativeFiles));
    assert(snap.reportedFileCount === snap.files.length, "export-vb-file-count", snap.reportedFileCount + " vs " + snap.files.length);
  } else if (op === "exportVbTokens") {
    assert(snap.exitCode === 0, "export-vb-tokens-exit", snap.stderr);
    assert(snap.taskBoardText.includes("' Token: 0x"), "export-vb-tokens", snap.taskBoardText.slice(0, 300));
    assert(snap.taskBoardText.includes("Public Async Function BuildReportAsync"), "export-vb-tokens-async", snap.taskBoardText.slice(0, 300));
    assert(snap.relativeFiles.every((f) => f.startsWith("DnSpy.SampleLibrary/")), "export-vb-tokens-single-tree", JSON.stringify(snap.relativeFiles));
    assert(snap.reportedFileCount === snap.files.length, "export-vb-tokens-file-count", snap.reportedFileCount + " vs " + snap.files.length);
  }
}

export default test<Act, State, { cli: typeof cli }>({
  id: "cli-vb-options-export",
  maxSteps: 6,
  hosts: { cli },
  state: () => ({ lastOp: "reset" }),
  choices(): Choice<Act>[] {
    return [
      choice<Act>({ op: "reset" }, 1),
      choice<Act>({ op: "decompileSpaces" }, 2),
      choice<Act>({ op: "decompileHexVb" }, 2),
      choice<Act>({ op: "exportVb" }, 2),
      choice<Act>({ op: "exportVbTokens" }, 1),
    ];
  },
  act(w, action) {
    w.state.lastOp = action.op;
    w.hosts.cli.send(action);
  },
  reply(w, sent, reply) {
    const snap = reply as Snap;
    const action = sent.action as Act;
    assert(snap.ok, "cli-ok-" + action.op, snap.stderr + snap.stdout.slice(0, 200));
    assertSnap(snap, action.op);
  },
  check(w) {
    const snap = w.snapshots.cli as Snap | undefined;
    if (snap)
      assert(snap.exitCode === 0 || snap.op === "reset", "cli-snapshot-exit", snap.op + ":" + snap.exitCode);
  },
});
