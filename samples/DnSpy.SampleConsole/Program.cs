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
		Console.WriteLine($"sum={result}");
		int total = 0;
		for (int i = 1; i <= 3; i++)
			total += i;
		Console.WriteLine($"total={total}");
		return 0;
	}

	// Alias for callers that look for a conventional BreakpointLine constant.
	public const int BreakpointLine = AddBreakpointLine;
}
