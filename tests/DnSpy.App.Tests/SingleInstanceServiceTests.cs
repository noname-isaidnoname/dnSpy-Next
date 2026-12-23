using DnSpy.App.Services;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SingleInstanceServiceTests
{
	private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
	{
		var deadline = Environment.TickCount64 + timeoutMs;
		while (!condition())
		{
			if (Environment.TickCount64 >= deadline)
				throw new Xunit.Sdk.XunitException("Timed out waiting for the condition.");
			await Task.Delay(10);
		}
	}

	[Fact]
	public async Task ForwardsArguments_ToRunningInstance_AndHandlesMultipleMessages()
	{
		string directory = Path.Combine(Path.GetTempPath(), "dnspy-single-instance-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		string endpoint = Path.Combine(directory, "single-instance.sock");
		try
		{
			using var server = new SingleInstanceService(endpoint);
			var received = new System.Collections.Concurrent.ConcurrentQueue<string[]>();
			server.Start(args =>
			{
				received.Enqueue(args);
				return Task.CompletedTask;
			});
			Assert.True(server.IsRunning);

			using var client = new SingleInstanceService(endpoint);
			Assert.True(client.TryForward(["first", "arg"], TimeSpan.FromSeconds(3)));
			await WaitUntilAsync(() => received.Count >= 1);
			Assert.Equal(["first", "arg"], received.TryDequeue(out var first) ? first : []);

			Assert.True(client.TryForward(["second"], TimeSpan.FromSeconds(3)));
			await WaitUntilAsync(() => received.Count >= 1);
			Assert.Equal(["second"], received.TryDequeue(out var second) ? second : []);
		}
		finally
		{
			try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
		}
	}

	[Fact]
	public void TryForward_ReturnsFalse_WhenNoListenerIsRunning()
	{
		string endpoint = Path.Combine(
			Path.GetTempPath(),
			"dnspy-single-instance-missing-" + Guid.NewGuid().ToString("N") + ".sock");
		using var client = new SingleInstanceService(endpoint);
		var started = Environment.TickCount64;
		Assert.False(client.TryForward(["ignored"], TimeSpan.FromMilliseconds(300)));
		Assert.True(Environment.TickCount64 - started < 2000);
	}
}
