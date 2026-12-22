using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DnSpy.Extension.Debugger;

internal sealed record DapResponse(string Command, bool Success, string? Message, JsonElement Body);

/// <summary>
/// Minimal, binary-safe Debug Adapter Protocol client over the stdio transport of a child process
/// (Samsung netcoredbg). Handles Content-Length framing, request/response correlation, adapter
/// events, reverse requests and process teardown.
/// </summary>
internal sealed class DapClient : IDisposable
{
	private readonly Process _process;
	private readonly Stream _input;
	private readonly Stream _output;
	private readonly object _writeGate = new();
	private readonly ConcurrentDictionary<int, TaskCompletionSource<DapResponse>> _pending = new();
	private readonly CancellationTokenSource _readCts = new();
	private readonly StringBuilder _stderr = new();
	private readonly object _stderrGate = new();
	private int _nextSeq;
	private int _closed;
	private bool _disposed;

	public DapClient(string executablePath, IEnumerable<string>? arguments = null, string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null)
	{
		var startInfo = new ProcessStartInfo
		{
			FileName = executablePath,
			WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		if (arguments is not null)
		{
			foreach (var argument in arguments)
				startInfo.ArgumentList.Add(argument);
		}

		ConfigureEnvironment(startInfo);
		if (environment is not null)
		{
			foreach (var pair in environment)
			{
				if (!string.IsNullOrEmpty(pair.Key))
					startInfo.Environment[pair.Key] = pair.Value ?? string.Empty;
			}
		}

		_process = new Process { StartInfo = startInfo };
		try
		{
			if (!_process.Start())
				throw new InvalidOperationException($"Failed to start the debug adapter '{executablePath}': the process did not start.");
		}
		catch (Exception ex) when (ex is not InvalidOperationException)
		{
			_process.Dispose();
			throw new InvalidOperationException($"Failed to start the debug adapter '{executablePath}': {ex.Message}", ex);
		}

		_input = _process.StandardInput.BaseStream;
		_output = _process.StandardOutput.BaseStream;

		_ = Task.Run(ReaderLoop);
		_ = Task.Run(StderrLoop);
	}

	public event Action<string, JsonElement>? EventReceived;
	public event Action<int?>? Exited;

	public bool HasExited
	{
		get
		{
			if (Volatile.Read(ref _closed) != 0)
				return true;
			try
			{
				return _process.HasExited;
			}
			catch
			{
				return true;
			}
		}
	}

	public string StderrTail
	{
		get
		{
			lock (_stderrGate)
				return _stderr.ToString();
		}
	}

	public async Task<DapResponse> SendRequestAsync(
		string command,
		object? arguments,
		TimeSpan timeout,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (HasExited)
			throw new InvalidOperationException($"The debug adapter is not running (cannot send '{command}').{FormatStderrSuffix()}");

		int seq = Interlocked.Increment(ref _nextSeq);
		var message = new Dictionary<string, object?>
		{
			["seq"] = seq,
			["type"] = "request",
			["command"] = command,
		};
		if (arguments is not null)
			message["arguments"] = arguments;

		byte[] payload;
		try
		{
			payload = JsonSerializer.SerializeToUtf8Bytes(message);
		}
		catch (Exception ex)
		{
			throw new InvalidOperationException($"Failed to serialize DAP request '{command}': {ex.Message}", ex);
		}

		var completion = new TaskCompletionSource<DapResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
		_pending[seq] = completion;
		if (HasExited)
		{
			_pending.TryRemove(seq, out _);
			throw new InvalidOperationException($"The debug adapter exited before '{command}' could be sent.{FormatStderrSuffix()}");
		}

		try
		{
			WriteFrame(payload);
		}
		catch (Exception ex)
		{
			_pending.TryRemove(seq, out _);
			throw new InvalidOperationException($"Failed to send DAP request '{command}': {ex.Message}{FormatStderrSuffix()}", ex);
		}

		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		if (timeout > TimeSpan.Zero)
			timeoutCts.CancelAfter(timeout);
		try
		{
			return await completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0.#}s waiting for the debug adapter to respond to '{command}'.{FormatStderrSuffix()}");
		}
		finally
		{
			_pending.TryRemove(seq, out _);
		}
	}

	private void WriteFrame(byte[] payload)
	{
		var header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
		lock (_writeGate)
		{
			if (_disposed)
				throw new ObjectDisposedException(nameof(DapClient));
			_input.Write(header, 0, header.Length);
			_input.Write(payload, 0, payload.Length);
			_input.Flush();
		}
	}

	private void WriteReverseResponse(JsonElement request)
	{
		try
		{
			int seq = Interlocked.Increment(ref _nextSeq);
			int requestSeq = 0;
			string? command = null;
			if (request.TryGetProperty("seq", out var seqElement) && seqElement.TryGetInt32(out int rs))
				requestSeq = rs;
			if (request.TryGetProperty("command", out var commandElement))
				command = commandElement.GetString();

			var response = new Dictionary<string, object?>
			{
				["seq"] = seq,
				["type"] = "response",
				["request_seq"] = requestSeq,
				["success"] = false,
				["command"] = command,
				["message"] = $"Request '{command}' is not supported.",
			};
			WriteFrame(JsonSerializer.SerializeToUtf8Bytes(response));
		}
		catch
		{
			// The adapter is going away; nothing useful can be done with a failed reverse response.
		}
	}

	private async Task ReaderLoop()
	{
		try
		{
			var reader = new BufferedByteReader(_output);
			while (true)
			{
				int contentLength = -1;
				while (true)
				{
					string? line = await reader.ReadLineAsync(_readCts.Token).ConfigureAwait(false);
					if (line is null)
					{
						HandleTransportClosed();
						return;
					}
					if (line.Length == 0)
						break;
					int colon = line.IndexOf(':');
					if (colon <= 0)
						continue;
					string name = line[..colon].Trim();
					string value = line[(colon + 1)..].Trim();
					if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
						int.TryParse(value, out int parsed) && parsed >= 0)
					{
						contentLength = parsed;
					}
				}

				if (contentLength < 0)
					continue;

				byte[]? payload = await reader.ReadExactAsync(contentLength, _readCts.Token).ConfigureAwait(false);
				if (payload is null)
				{
					HandleTransportClosed();
					return;
				}

				JsonDocument document;
				try
				{
					document = JsonDocument.Parse(payload);
				}
				catch
				{
					continue;
				}

				using (document)
					DispatchMessage(document.RootElement);
			}
		}
		catch (OperationCanceledException)
		{
			HandleTransportClosed();
		}
		catch (ObjectDisposedException)
		{
			HandleTransportClosed();
		}
		catch (IOException)
		{
			HandleTransportClosed();
		}
		catch
		{
			HandleTransportClosed();
		}
	}

	private void DispatchMessage(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
			return;
		string? type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
		if (type == "response")
		{
			if (!root.TryGetProperty("request_seq", out var requestSeqElement) || !requestSeqElement.TryGetInt32(out int requestSeq))
				return;
			if (!_pending.TryRemove(requestSeq, out var completion))
				return;

			string command = root.TryGetProperty("command", out var commandElement) ? commandElement.GetString() ?? string.Empty : string.Empty;
			bool success = root.TryGetProperty("success", out var successElement) && successElement.ValueKind == JsonValueKind.True;
			string? message = root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String
				? messageElement.GetString()
				: null;
			JsonElement body = default;
			if (root.TryGetProperty("body", out var bodyElement) && bodyElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
				body = bodyElement.Clone();

			completion.TrySetResult(new DapResponse(command, success, message, body));
			return;
		}

		if (type == "event")
		{
			string? eventName = root.TryGetProperty("event", out var eventElement) ? eventElement.GetString() : null;
			if (string.IsNullOrEmpty(eventName))
				return;
			JsonElement body = default;
			if (root.TryGetProperty("body", out var bodyElement) && bodyElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
				body = bodyElement.Clone();

			try
			{
				EventReceived?.Invoke(eventName, body);
			}
			catch
			{
				// A subscriber must not kill the protocol reader.
			}
			return;
		}

		if (type == "request")
		{
			WriteReverseResponse(root);
		}
	}

	private async Task StderrLoop()
	{
		try
		{
			var reader = new StreamReader(_process.StandardError.BaseStream, Encoding.UTF8);
			var buffer = new char[1024];
			while (true)
			{
				int read = await reader.ReadAsync(buffer.AsMemory(), _readCts.Token).ConfigureAwait(false);
				if (read <= 0)
					return;
				lock (_stderrGate)
				{
					if (_stderr.Length > 16 * 1024)
						_stderr.Remove(0, _stderr.Length - 8 * 1024);
					_stderr.Append(buffer, 0, read);
				}
			}
		}
		catch
		{
			// Stderr is only diagnostic; ignore read failures.
		}
	}

	private void HandleTransportClosed()
	{
		if (Interlocked.Exchange(ref _closed, 1) != 0)
			return;

		int? exitCode = null;
		try
		{
			if (_process.HasExited)
				exitCode = _process.ExitCode;
		}
		catch
		{
		}

		var exception = new InvalidOperationException(
			$"The debug adapter exited unexpectedly{(exitCode is not null ? $" (exit code {exitCode})" : string.Empty)}.{FormatStderrSuffix()}");
		foreach (var pair in _pending)
		{
			if (_pending.TryRemove(pair.Key, out var completion))
				completion.TrySetException(exception);
		}

		try
		{
			Exited?.Invoke(exitCode);
		}
		catch
		{
		}
	}

	private string FormatStderrSuffix()
	{
		string tail = StderrTail.Trim();
		if (tail.Length == 0)
			return string.Empty;
		if (tail.Length > 600)
			tail = tail[^600..];
		return $" Adapter stderr: {tail}";
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;

		try
		{
			_readCts.Cancel();
		}
		catch
		{
		}

		try
		{
			_input.Close();
		}
		catch
		{
		}

		try
		{
			if (!_process.HasExited)
				_process.Kill(entireProcessTree: true);
		}
		catch
		{
		}

		try
		{
			_process.WaitForExit(2000);
		}
		catch
		{
		}

		HandleTransportClosed();

		try
		{
			_process.Dispose();
		}
		catch
		{
		}

		try
		{
			_readCts.Dispose();
		}
		catch
		{
		}
	}

	/// <summary>
	/// .NET 11 runtime builds link libmscordaccore.so against libunwind-x86_64 symbols without
	/// recording a DT_NEEDED entry, so loading libmscordbi.so from the debugger process fails with
	/// CORDBG_E_DEBUG_COMPONENT_MISSING unless libunwind is already in the global symbol scope.
	/// Preloading it for the adapter makes debugger startup work with .NET 11 targets.
	/// </summary>
	private static void ConfigureEnvironment(ProcessStartInfo startInfo)
	{
		if (!OperatingSystem.IsLinux())
			return;

		string? libunwind = FindLibUnwind();
		if (libunwind is null)
			return;

		string? existing = startInfo.Environment.TryGetValue("LD_PRELOAD", out var value)
			? value
			: Environment.GetEnvironmentVariable("LD_PRELOAD");
		startInfo.Environment["LD_PRELOAD"] = string.IsNullOrWhiteSpace(existing)
			? libunwind
			: libunwind + ":" + existing;
	}

	private static string? FindLibUnwind()
	{
		string[] candidateDirectories = RuntimeInformation.ProcessArchitecture switch
		{
			Architecture.X64 => new[]
			{
				"/usr/lib", "/usr/lib64", "/lib", "/lib64",
				"/usr/lib/x86_64-linux-gnu", "/lib/x86_64-linux-gnu",
			},
			Architecture.Arm64 => new[]
			{
				"/usr/lib", "/usr/lib64", "/lib", "/lib64",
				"/usr/lib/aarch64-linux-gnu", "/lib/aarch64-linux-gnu",
			},
			_ => Array.Empty<string>(),
		};
		string[] fileNames = RuntimeInformation.ProcessArchitecture switch
		{
			Architecture.X64 => new[] { "libunwind-x86_64.so.8", "libunwind-x86_64.so" },
			Architecture.Arm64 => new[] { "libunwind-aarch64.so.8", "libunwind-aarch64.so" },
			_ => Array.Empty<string>(),
		};

		foreach (var directory in candidateDirectories)
		{
			foreach (var fileName in fileNames)
			{
				string candidate = Path.Combine(directory, fileName);
				if (File.Exists(candidate))
					return candidate;
			}
		}

		string? libraryPath = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
		if (!string.IsNullOrEmpty(libraryPath))
		{
			foreach (var directory in libraryPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
			{
				foreach (var fileName in fileNames)
				{
					string candidate = Path.Combine(directory, fileName);
					if (File.Exists(candidate))
						return candidate;
				}
			}
		}
		return null;
	}

	private sealed class BufferedByteReader
	{
		private readonly Stream _stream;
		private readonly byte[] _buffer = new byte[8192];
		private int _position;
		private int _length;

		public BufferedByteReader(Stream stream) => _stream = stream;

		private async ValueTask<int> ReadByteAsync(CancellationToken cancellationToken)
		{
			if (_position >= _length)
			{
				_length = await _stream.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
				_position = 0;
				if (_length <= 0)
					return -1;
			}
			return _buffer[_position++];
		}

		public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
		{
			var bytes = new List<byte>(64);
			while (true)
			{
				int b = await ReadByteAsync(cancellationToken).ConfigureAwait(false);
				if (b < 0)
					return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
				if (b == '\n')
				{
					if (bytes.Count > 0 && bytes[^1] == '\r')
						bytes.RemoveAt(bytes.Count - 1);
					return Encoding.UTF8.GetString(bytes.ToArray());
				}
				bytes.Add((byte)b);
			}
		}

		public async Task<byte[]?> ReadExactAsync(int count, CancellationToken cancellationToken)
		{
			if (count == 0)
				return Array.Empty<byte>();
			var result = new byte[count];
			int offset = 0;
			while (offset < count)
			{
				if (_position < _length)
				{
					int take = Math.Min(count - offset, _length - _position);
					Buffer.BlockCopy(_buffer, _position, result, offset, take);
					_position += take;
					offset += take;
				}
				else
				{
					_length = await _stream.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
					_position = 0;
					if (_length <= 0)
						return null;
				}
			}
			return result;
		}
	}
}
