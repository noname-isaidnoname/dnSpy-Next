using System;

namespace DnSpy.SampleConsole;

public static class Program
{
	// Line (1-based) of "return sum;" inside Add (where sum == 5); kept in sync with Program.cs.
	public const int AddBreakpointLine = 13;

	public static int Add(int a, int b)
	{
		int sum = a + b;
		return sum;
	}

	public static int Main(string[] args)
	{
		int result = Add(2, 3);
		if (args.Length > 0 && args[0] == "--freeze-test")
		{
			RunFreezeTest();
			return 0;
		}
		Console.WriteLine($"sum={result}");
		int total = 0;
		for (int i = 1; i <= 3; i++)
			total += i;
		Console.WriteLine($"total={total}");
		return 0;
	}

	// Alias for callers that look for a conventional BreakpointLine constant.
	public const int BreakpointLine = AddBreakpointLine;

	private static int freezeCounter;
	private static bool freezeStop;

	private static void FreezeWorker()
	{
		while (!System.Threading.Volatile.Read(ref freezeStop))
		{
			System.Threading.Interlocked.Increment(ref freezeCounter);
			System.Threading.Thread.Sleep(1);
		}
	}

	private static void RunFreezeTest()
	{
		var worker = new System.Threading.Thread(FreezeWorker) { IsBackground = true, Name = "freeze-worker" };
		worker.Start();
		System.Threading.Thread.Sleep(100);
		int before = System.Threading.Volatile.Read(ref freezeCounter);
		System.Threading.Thread.Sleep(250);
		int after = System.Threading.Volatile.Read(ref freezeCounter);
		Console.WriteLine($"freeze-before={before} after={after}");
		while (System.Threading.Volatile.Read(ref freezeCounter) == after)
			System.Threading.Thread.Sleep(1);
		Console.WriteLine($"freeze-resumed={System.Threading.Volatile.Read(ref freezeCounter) > after}");
		System.Threading.Volatile.Write(ref freezeStop, true);
		worker.Join();
	}
}
