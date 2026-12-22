using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using DnSpy.App.Services;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

/// <summary>One colored segment shown in the REPL transcript view.</summary>
public sealed record ReplColorRun(string Text, IBrush? Foreground);

/// <summary>
/// One rendered line of the interactive REPL transcript. Keeps plain text for automation/tests
/// and carries colored runs for semantic/REPL output colors.
/// </summary>
public sealed class ReplOutputLine
{
	public int LineNumber { get; init; }
	public string Text { get; init; } = "";
	public bool IsError { get; init; }
	public bool IsInput { get; init; }
	public bool IsPrompt => IsInput;
	public IReadOnlyList<ScriptTextRun> ColorRuns { get; init; } = Array.Empty<ScriptTextRun>();
	public IReadOnlyList<ReplColorRun> Runs
	{
		get
		{
			if (ColorRuns.Count == 0)
				return new[] { new ReplColorRun(Text, BrushFor(IsError ? ScriptColorKind.Error : ScriptColorKind.Text)) };
			return ColorRuns.Select(r => new ReplColorRun(r.Text, BrushFor(r.Color))).ToArray();
		}
	}

	private static IBrush BrushFor(ScriptColorKind color)
	{
		var p = ThemeManager.Current;
		var c = color switch
		{
			ScriptColorKind.Error => p.Error,
			ScriptColorKind.Warning => Color.Parse("#D7BA7D"),
			ScriptColorKind.Success => Color.Parse("#6A9955"),
			ScriptColorKind.Console => p.TextPrimary,
			ScriptColorKind.Keyword => p.SyntaxKeyword,
			ScriptColorKind.String => p.SyntaxString,
			ScriptColorKind.Number => p.SyntaxNumber,
			ScriptColorKind.Comment => p.SyntaxComment,
			ScriptColorKind.TypeName => p.SyntaxTypeName,
			ScriptColorKind.MethodName => p.SyntaxMethodName,
			ScriptColorKind.Local => p.SyntaxLocal,
			ScriptColorKind.Preprocessor => p.SyntaxPreprocessor,
			ScriptColorKind.Accent => p.Accent,
			ScriptColorKind.Muted => p.TextSecondary,
			_ => p.TextPrimary,
		};
		return new ImmutableSolidColorBrush(c);
	}
}

/// <summary>
/// Bounded 100-entry REPL command history ring with baseline selection/search semantics
/// (adapted from dnSpy's ReplCommands, GPLv3).
/// </summary>
public sealed class ReplHistory
{
	public const int MaxCommands = 100;
	private readonly List<string> _commands = new();
	private int _firstIndex;
	private int? _selectedIndex;

	public int Count => _commands.Count;
	public int Capacity => MaxCommands;
	public bool HasCommands => _commands.Count > 0;
	public bool CanSelectPrevious => HasCommands;
	public bool CanSelectNext => HasCommands && _selectedIndex is not null;

	public IReadOnlyList<string> Items
	{
		get
		{
			var result = new List<string>(_commands.Count);
			for (int i = 0; i < _commands.Count; i++)
				result.Add(_commands[(_firstIndex + i) % _commands.Count]);
			return result;
		}
	}

	public string? SelectedCommand
	{
		get
		{
			if (!HasCommands || _selectedIndex is null)
				return null;
			return _commands[_selectedIndex.Value];
		}
	}

	private int LastCommandIndex
	{
		get
		{
			if (!HasCommands)
				return -1;
			return (_firstIndex + _commands.Count - 1) % _commands.Count;
		}
	}

	private IEnumerable<(int Index, string Command)> PreviousCommands
	{
		get
		{
			if (!HasCommands)
				yield break;
			if (_selectedIndex is null)
				yield return (LastCommandIndex, _commands[LastCommandIndex]);
			int index = _selectedIndex is null ? LastCommandIndex : _selectedIndex.Value;
			while (index != _firstIndex)
			{
				index = (index - 1 + _commands.Count) % _commands.Count;
				yield return (index, _commands[index]);
			}
		}
	}

	private IEnumerable<(int Index, string Command)> NextCommands
	{
		get
		{
			if (!HasCommands || _selectedIndex is null)
				yield break;
			int index = _selectedIndex.Value;
			int last = LastCommandIndex;
			if (index == last)
				yield break;
			do
			{
				index = (index + 1) % _commands.Count;
				yield return (index, _commands[index]);
			}
			while (last != index);
		}
	}

	public bool SelectPrevious(string? text = null)
	{
		foreach (var entry in PreviousCommands)
		{
			if (string.IsNullOrEmpty(text) || entry.Command.Contains(text, StringComparison.Ordinal))
			{
				_selectedIndex = entry.Index;
				return true;
			}
		}
		return false;
	}

	public bool SelectNext(string? text = null)
	{
		foreach (var entry in NextCommands)
		{
			if (string.IsNullOrEmpty(text) || entry.Command.Contains(text, StringComparison.Ordinal))
			{
				_selectedIndex = entry.Index;
				return true;
			}
		}
		return false;
	}

	public void Add(string command)
	{
		if (command is null)
			return;
		if (_commands.Count >= MaxCommands)
		{
			_commands[_firstIndex] = command;
			_firstIndex = (_firstIndex + 1) % MaxCommands;
		}
		else
		{
			_commands.Add(command);
		}
		_selectedIndex = null;
	}

	public void ResetSelection() => _selectedIndex = null;

	public void Clear()
	{
		_commands.Clear();
		_firstIndex = 0;
		_selectedIndex = null;
	}
}
