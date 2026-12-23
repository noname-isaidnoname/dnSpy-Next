import { spawn, type ChildProcessWithoutNullStreams } from "node:child_process";
import { createInterface, type Interface } from "node:readline";
import { fileURLToPath } from "node:url";

// Real app under test: the headless Avalonia CodeView tooltip state machine
// (tests/DnSpy.App.TearHost drives the actual CodeView + Popup implementation).
const harnessDll = fileURLToPath(
  new URL("../DnSpy.App.TearHost/bin/Debug/net11.0/DnSpy.App.TearHost.dll", import.meta.url),
);

export class Harness {
  private proc: ChildProcessWithoutNullStreams;
  private lines: Interface;
  private queue: string[] = [];
  private waiter: ((line: string) => void) | null = null;
  private stderr = "";

  constructor() {
    const dotnet = process.env.DOTNET_HOST_PATH ?? (Bun.which("dotnet") ?? "dotnet");
    this.proc = spawn(dotnet, [harnessDll], { stdio: ["pipe", "pipe", "pipe"] });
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
        console.error(`tear host exited ${code}: ${this.stderr}`);
      }
    });
  }

  async request(req: Record<string, unknown>): Promise<any> {
    this.proc.stdin.write(JSON.stringify(req) + "\n");
    const line = this.queue.length > 0 ? this.queue.shift()! : await new Promise<string>((resolve) => { this.waiter = resolve; });
    return JSON.parse(line);
  }

  dispose() {
    try { this.lines.close(); this.proc.kill(); } catch { /* ignore */ }
  }
}

let harness: Harness | null = null;
export function getHarness(): Harness {
  if (!harness) {
    harness = new Harness();
    process.on("exit", () => harness?.dispose());
  }
  return harness;
}
