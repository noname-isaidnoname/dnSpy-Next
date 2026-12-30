import { spawn, type ChildProcessWithoutNullStreams } from "node:child_process";
import { createInterface, type Interface } from "node:readline";
import { fileURLToPath } from "node:url";

// Persistent headless host for the real CLI (tests/DnSpy.Cli.TearHost invokes
// DnSpy.Cli.Program.Main in-process for each request).
const hostDll = fileURLToPath(
  new URL("../DnSpy.Cli.TearHost/bin/Debug/net11.0/DnSpy.Cli.TearHost.dll", import.meta.url),
);

export class CliHarness {
  private proc: ChildProcessWithoutNullStreams;
  private lines: Interface;
  private queue: string[] = [];
  private waiter: ((line: string) => void) | null = null;
  private stderr = "";

  constructor() {
    const dotnet = process.env.DOTNET_HOST_PATH ?? (Bun.which("dotnet") ?? "dotnet");
    this.proc = spawn(dotnet, [hostDll], { stdio: ["pipe", "pipe", "pipe"] });
    this.lines = createInterface({ input: this.proc.stdout });
    this.lines.on("line", (line) => {
      if (this.waiter) {
        const w = this.waiter;
        this.waiter = null;
        w(line);
      } else {
        this.queue.push(line);
      }
    });
    this.proc.stderr.on("data", (d) => { this.stderr += String(d); });
    this.proc.on("exit", (code) => {
      if (code !== 0 && this.queue.length === 0) {
        console.error(`cli tear host exited ${code}: ${this.stderr}`);
      }
    });
  }

  async run(args: string[]): Promise<{ exitCode: number; stdout: string; stderr: string }> {
    this.proc.stdin.write(JSON.stringify({ args }) + "\n");
    const line = this.queue.length > 0 ? this.queue.shift()! : await new Promise<string>((resolve) => { this.waiter = resolve; });
    return JSON.parse(line);
  }

  dispose() {
    try { this.lines.close(); this.proc.kill(); } catch { /* ignore */ }
  }
}

let harness: CliHarness | null = null;
export function getCliHarness(): CliHarness {
  if (!harness) {
    harness = new CliHarness();
    process.on("exit", () => harness?.dispose());
  }
  return harness;
}
