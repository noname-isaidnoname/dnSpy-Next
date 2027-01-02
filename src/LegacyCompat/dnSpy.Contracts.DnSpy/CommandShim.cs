// GPLv3-compatible classic dnSpy Command contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Windows.Input;




namespace dnSpy.Contracts.Command {
	public static class CommandConstants {
		public static readonly Guid StandardGroup = new Guid("14608CB3-3965-49B2-A8A9-46CDBB4E2E30");

		public static readonly Guid TextEditorGroup = new Guid("2313BC9A-8895-4390-87BF-FA563F35B33B");

		public static readonly Guid ReplGroup = new Guid("8DBB0C94-6B10-4AC3-A715-CC4D478F7B67");

		public static readonly Guid OutputTextPaneGroup = new Guid("091D1F2F-175A-4BD9-A0F3-C5F052D22D75");

		public static readonly Guid TextReferenceGroup = new Guid("8D5BC6C7-C013-4401-9ADC-62B411573F3C");

		public static readonly Guid BookmarkGroup = new Guid("BF33ED4E-B503-4D95-995D-F5C5A4541923");

		public static readonly Guid HexEditorGroup = new Guid("3C6A823B-CF80-4D19-914E-498F773DEC7E");
	}
}



namespace dnSpy.Contracts.Command {
	public readonly struct CommandInfo {
		public Guid Group { get; }

		public int ID { get; }

		public object? Arguments { get; }

		public CommandInfo(Guid group, int id, object? arguments = null) {
			Group = group;
			ID = id;
			Arguments = arguments;
		}
	}
}


namespace dnSpy.Contracts.Command {
	public static class CommandInfoProviderOrder {
		public const double Default = 100000;

		public const double TextEditor = 50000;

		public const double TextReferences = TextEditor - 2000;

		public const double DocumentViewer = TextEditor - 3000;

		public const double Bookmarks = TextEditor - 4000;

		public const double REPL = TextEditor - 3000;

		public const double OutputTextPane = TextEditor - 3000;

		public const double EditCode = TextEditor - 3000;

		public const double HexEditor = TextEditor;
	}
}


namespace dnSpy.Contracts.Command {
	public static class CommandTargetFilterOrder {
		public const double TextEditor = 50000;

		public const double UndoRedo = TextEditor - 1;

		public const double SearchServiceFocused = TextEditor - 1000000;

		public const double SearchService = TextEditor - 1000;

		public const double DocumentViewer = TextEditor - 3000;

		public const double REPL = TextEditor - 3000;

		public const double OutputTextPane = TextEditor - 3000;

		public const double EditCode = TextEditor - 3000;

		public const double Bookmarks = TextEditor - 4000;

		public const double IntellisenseSessionStack = TextEditor - 4000;

		public const double IntellisenseDefaultStatmentCompletion = IntellisenseSessionStack - 1000;

		public const double IntellisenseRoslynStatmentCompletion = IntellisenseDefaultStatmentCompletion - 1000;

		public const double IntellisenseRoslynSignatureHelp = IntellisenseRoslynStatmentCompletion - 1000;

		public const double IntellisenseRoslynQuickInfo = IntellisenseRoslynSignatureHelp - 1000;

		public const double HexEditor = TextEditor;

		public const double HexIntellisenseSessionStack = HexEditor - 4000;

		public const double HexDefaultIntellisenseQuickInfo = HexIntellisenseSessionStack - 1000;

		public const double HexViewSearchServiceFocused = HexEditor - 1000000;

		public const double HexViewSearchService = HexEditor - 1000;
	}
}



namespace dnSpy.Contracts.Command {
	public readonly struct CommandShortcut {
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
		public KeyShortcut KeyShortcut { get; }
		public CommandInfo CommandInfo { get; }

		public static CommandShortcut Create(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.None), cmd);
		public static CommandShortcut Control(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Control), cmd);
		public static CommandShortcut Shift(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Shift), cmd);
		public static CommandShortcut Alt(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Alt), cmd);
		public static CommandShortcut ShiftAlt(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Alt | ModifierKeys.Shift), cmd);
		public static CommandShortcut CtrlShift(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Control | ModifierKeys.Shift), cmd);
		public static CommandShortcut CtrlAlt(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Control | ModifierKeys.Alt), cmd);
		public static CommandShortcut CtrlShiftAlt(Key key, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt), cmd);
		public static CommandShortcut Create(KeyInput key1, KeyInput key2, CommandInfo cmd) => new CommandShortcut(new KeyShortcut(key1, key2), cmd);

		public CommandShortcut(KeyShortcut shortcut, CommandInfo cmd) {
			KeyShortcut = shortcut;
			CommandInfo = cmd;
		}
	}
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
}


namespace dnSpy.Contracts.Command {
	public enum CommandTargetStatus {
		Handled,

		NotHandled,

		LetWpfHandleCommand,
	}
}



namespace dnSpy.Contracts.Command {
	public interface ICommandInfoProvider {
		IEnumerable<CommandShortcut> GetCommandShortcuts(object target);
	}

	public interface ICommandInfoProvider2 : ICommandInfoProvider {
		CommandInfo? CreateFromTextInput(object target, string text);
	}

	public interface ICommandInfoProviderMetadata {
		double Order { get; }
	}

	[MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
	public sealed class ExportCommandInfoProviderAttribute : ExportAttribute, ICommandInfoProviderMetadata {
		public ExportCommandInfoProviderAttribute(double order)
			: base(typeof(ICommandInfoProvider)) => Order = order;

		public double Order { get; set; }
	}
}


namespace dnSpy.Contracts.Command {
	public interface ICommandTargetCollection : ICommandTarget {
		void AddFilter(ICommandTargetFilter filter, double order);

		void RemoveFilter(ICommandTargetFilter filter);
	}
}


namespace dnSpy.Contracts.Command {
	public interface ICommandTargetCollectionProvider {
		ICommandTargetCollection CommandTarget { get; }
	}
}



namespace dnSpy.Contracts.Command {
	public interface ICommandTarget {
		CommandTargetStatus Execute(Guid group, int cmdId, object? args = null);

		CommandTargetStatus Execute(Guid group, int cmdId, object? args, ref object? result);

		CommandTargetStatus CanExecute(Guid group, int cmdId);
	}
}



namespace dnSpy.Contracts.Command {
	public interface ICommandTargetFilter : ICommandTarget, IDisposable {
		void SetNextCommandTarget(ICommandTarget commandTarget);
	}
}



namespace dnSpy.Contracts.Command {
	public interface ICommandTargetFilterProvider {
		ICommandTargetFilter? Create(object target);
	}

	public interface ICommandTargetFilterProviderMetadata {
		double Order { get; }
	}

	[MetadataAttribute, AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
	public sealed class ExportCommandTargetFilterProviderAttribute : ExportAttribute, ICommandTargetFilterProviderMetadata {
		public ExportCommandTargetFilterProviderAttribute(double order)
			: base(typeof(ICommandTargetFilterProvider)) => Order = order;

		public double Order { get; set; }
	}
}



namespace dnSpy.Contracts.Command {
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
	public readonly struct KeyInput : IEquatable<KeyInput> {
		public static readonly KeyInput Default = new KeyInput(Key.None, ModifierKeys.None);

		public Key Key { get; }
		public ModifierKeys Modifiers { get; }

		public static KeyInput Create(Key key) => new KeyInput(key, ModifierKeys.None);
		public static KeyInput Control(Key key) => new KeyInput(key, ModifierKeys.Control);
		public static KeyInput Shift(Key key) => new KeyInput(key, ModifierKeys.Shift);
		public static KeyInput Alt(Key key) => new KeyInput(key, ModifierKeys.Alt);
		public static KeyInput ShiftAlt(Key key) => new KeyInput(key, ModifierKeys.Alt | ModifierKeys.Shift);
		public static KeyInput CtrlShift(Key key) => new KeyInput(key, ModifierKeys.Control | ModifierKeys.Shift);
		public static KeyInput CtrlAlt(Key key) => new KeyInput(key, ModifierKeys.Control | ModifierKeys.Alt);
		public static KeyInput CtrlShiftAlt(Key key) => new KeyInput(key, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt);

		public KeyInput(Key key, ModifierKeys modifiers) {
			Key = key;
			Modifiers = modifiers;
		}

		public KeyInput(KeyEventArgs e) {
			Key = e.Key;
			Modifiers = Keyboard.Modifiers;
		}

		public static bool operator ==(KeyInput a, KeyInput b) => a.Equals(b);
		public static bool operator !=(KeyInput a, KeyInput b) => !a.Equals(b);
		public bool Equals(KeyInput other) => Key == other.Key && Modifiers == other.Modifiers;
		public override bool Equals(object? obj) => obj is KeyInput && Equals((KeyInput)obj);
		public override int GetHashCode() => ((int)Key).GetHashCode() ^ ((int)Modifiers).GetHashCode();
		public override string ToString() => Modifiers == ModifierKeys.None ? GetKeyName() : $"{GetModifiers()}+{GetKeyName()}";

		string GetModifiers() {
			switch (Modifiers) {
			case ModifierKeys.None: return string.Empty;
			case ModifierKeys.Control: return "Ctrl";
			case ModifierKeys.Shift: return "Shift";
			case ModifierKeys.Alt: return "Alt";
			case ModifierKeys.Control | ModifierKeys.Shift: return "Ctrl+Shift";
			case ModifierKeys.Control | ModifierKeys.Alt: return "Ctrl+Alt";
			case ModifierKeys.Shift | ModifierKeys.Alt: return "Shift+Alt";
			case ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt: return "Ctrl+Shift+Alt";
			default: return "???";
			}
		}

		string GetKeyName() {
			if (Key == Key.PageDown)
				return nameof(Key.PageDown);
			if (Key == Key.PageUp)
				return nameof(Key.PageUp);
			return Key.ToString();
		}
	}
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
}



namespace dnSpy.Contracts.Command {
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
	public readonly struct KeyShortcut : IEquatable<KeyShortcut> {
		public KeyInput KeyInput1 { get; }
		public KeyInput KeyInput2 { get; }

		public bool HasTwoKeyInputs => KeyInput2 != KeyInput.Default;

		public static KeyShortcut Create(Key key) => new KeyShortcut(key, ModifierKeys.None);
		public static KeyShortcut Control(Key key) => new KeyShortcut(key, ModifierKeys.Control);
		public static KeyShortcut Shift(Key key) => new KeyShortcut(key, ModifierKeys.Shift);
		public static KeyShortcut Alt(Key key) => new KeyShortcut(key, ModifierKeys.Alt);
		public static KeyShortcut ShiftAlt(Key key) => new KeyShortcut(key, ModifierKeys.Alt | ModifierKeys.Shift);
		public static KeyShortcut CtrlShift(Key key) => new KeyShortcut(key, ModifierKeys.Control | ModifierKeys.Shift);
		public static KeyShortcut CtrlAlt(Key key) => new KeyShortcut(key, ModifierKeys.Control | ModifierKeys.Alt);
		public static KeyShortcut CtrlShiftAlt(Key key) => new KeyShortcut(key, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt);

		public KeyShortcut(Key key, ModifierKeys modifiers) {
			KeyInput1 = new KeyInput(key, modifiers);
			KeyInput2 = KeyInput.Default;
		}

		public KeyShortcut(KeyInput keyInput1, KeyInput keyInput2) {
			KeyInput1 = keyInput1;
			KeyInput2 = keyInput2;
		}

		public static bool operator ==(KeyShortcut a, KeyShortcut b) => a.Equals(b);
		public static bool operator !=(KeyShortcut a, KeyShortcut b) => !a.Equals(b);
		public bool Equals(KeyShortcut other) => KeyInput1 == other.KeyInput1 && KeyInput2 == other.KeyInput2;
		public override bool Equals(object? obj) => obj is KeyShortcut && Equals((KeyShortcut)obj);
		public override int GetHashCode() => KeyInput1.GetHashCode() ^ KeyInput2.GetHashCode();
		public override string ToString() => HasTwoKeyInputs ? $"{KeyInput1}, {KeyInput2}" : KeyInput1.ToString();
	}
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
}


namespace dnSpy.Contracts.Command {
	public enum StandardIds {
		Unknown,

		Copy,

		Cut,

		Paste,

		Undo,

		Redo,

		Find,

		Replace,

		IncrementalSearchForward,

		IncrementalSearchBackward,

		FindNext,

		FindPrevious,

		FindNextSelected,

		FindPreviousSelected,
	}
}


namespace dnSpy.Contracts.Command {
	public enum TextEditorIds {
		TYPECHAR,
		BACKSPACE,
		RETURN,
		TAB,
		BACKTAB,
		DELETE,
		LEFT,
		LEFT_EXT,
		RIGHT,
		RIGHT_EXT,
		UP,
		UP_EXT,
		DOWN,
		DOWN_EXT,
		HOME,
		HOME_EXT,
		END,
		END_EXT,
		BOL,
		BOL_EXT,
		FIRSTCHAR,
		FIRSTCHAR_EXT,
		EOL,
		EOL_EXT,
		LASTCHAR,
		LASTCHAR_EXT,
		PAGEUP,
		PAGEUP_EXT,
		PAGEDN,
		PAGEDN_EXT,
		TOPLINE,
		TOPLINE_EXT,
		BOTTOMLINE,
		BOTTOMLINE_EXT,
		SCROLLUP,
		SCROLLDN,
		SCROLLPAGEUP,
		SCROLLPAGEDN,
		SCROLLLEFT,
		SCROLLRIGHT,
		SCROLLBOTTOM,
		SCROLLCENTER,
		SCROLLTOP,
		SELECTALL,
		SELTABIFY,
		SELUNTABIFY,
		SELLOWCASE,
		SELUPCASE,
		SELTOGGLECASE,
		SELTITLECASE,
		SELSWAPANCHOR,
		GOTOLINE,
		GOTOBRACE,
		GOTOBRACE_EXT,
		TOGGLE_OVERTYPE_MODE,
		CUTLINE,
		DELETELINE,
		DELETEBLANKLINES,
		DELETEWHITESPACE,
		DELETETOEOL,
		DELETETOBOL,
		OPENLINEABOVE,
		OPENLINEBELOW,
		INDENT,
		UNINDENT,
		TRANSPOSECHAR,
		TRANSPOSEWORD,
		TRANSPOSELINE,
		SELECTCURRENTWORD,
		DELETEWORDRIGHT,
		DELETEWORDLEFT,
		WORDPREV,
		WORDPREV_EXT,
		WORDNEXT,
		WORDNEXT_EXT,
		CANCEL,
		TOGGLEVISSPACE,
		COMPLETEWORD,
		SHOWMEMBERLIST,
		FIRSTNONWHITEPREV,
		FIRSTNONWHITENEXT,
		LEFT_EXT_COL,
		RIGHT_EXT_COL,
		UP_EXT_COL,
		DOWN_EXT_COL,
		TOGGLEWORDWRAP,
		BOL_EXT_COL,
		EOL_EXT_COL,
		WORDPREV_EXT_COL,
		WORDNEXT_EXT_COL,
		ECMD_CONVERTTABSTOSPACES,
		ECMD_CONVERTSPACESTOTABS,
		EditorLineFirstColumn,
		EditorLineFirstColumnExtend,
		ToggleConsumeFirstCompletionMode,
		ZoomIn,
		ZoomOut,
		ZoomReset,
		MoveSelLinesUp,
		MoveSelLinesDown,
		SmartBreakLine,
		DECREASEFILTER,
		INCREASEFILTER,
		QUICKINFO,
		PARAMINFO,
	}
}


namespace dnSpy.Contracts.Command {
	public enum ReplIds {
		CopyCode,

		Submit,

		NewLineDontSubmit,

		ClearInput,

		ClearScreen,

		Reset,

		SelectPreviousCommand,

		SelectNextCommand,

		SelectSameTextPreviousCommand,

		SelectSameTextNextCommand,
	}
}



namespace dnSpy.Contracts.Command {
	public enum OutputTextPaneIds {
		ClearAll,
	}
}


namespace dnSpy.Contracts.Command {
	public enum TextReferenceIds {
		MoveToNextReference,

		MoveToPreviousReference,

		MoveToNextDefinition,

		MoveToPreviousDefinition,

		FollowReference,

		FollowReferenceNewTab,
	}
}



namespace dnSpy.Contracts.Command {
	public enum HexEditorIds {
		TYPECHAR,
		BACKSPACE,
		RETURN,
		TAB,
		BACKTAB,
		DELETE,
		LEFT,
		LEFT_EXT,
		RIGHT,
		RIGHT_EXT,
		UP,
		UP_EXT,
		DOWN,
		DOWN_EXT,
		HOME,
		HOME_EXT,
		END,
		END_EXT,
		BOL,
		BOL_EXT,
		EOL,
		EOL_EXT,
		PAGEUP,
		PAGEUP_EXT,
		PAGEDN,
		PAGEDN_EXT,
		TOPLINE,
		TOPLINE_EXT,
		BOTTOMLINE,
		BOTTOMLINE_EXT,
		SCROLLUP,
		SCROLLDN,
		SCROLLPAGEUP,
		SCROLLPAGEDN,
		SCROLLLEFT,
		SCROLLRIGHT,
		SCROLLBOTTOM,
		SCROLLCENTER,
		SCROLLTOP,
		SELECTALL,
		SELSWAPANCHOR,
		TOGGLE_OVERTYPE_MODE,
		DELETELINE,
		DELETETOEOL,
		DELETETOBOL,
		SELECTCURRENTWORD,
		WORDPREV,
		WORDPREV_EXT,
		WORDNEXT,
		WORDNEXT_EXT,
		CANCEL,
		ZoomIn,
		ZoomOut,
		ZoomReset,
		QUICKINFO,
		DECREASEFILTER,
		INCREASEFILTER,
		CopyText,
		CopyUtf8String,
		CopyUnicodeString,
		CopyCSharpArray,
		CopyVisualBasicArray,
		CopyOffset,
		CopyValue,
		CopyUInt16,
		CopyUInt16BigEndian,
		CopyUInt32,
		CopyUInt32BigEndian,
		CopyUInt64,
		CopyUInt64BigEndian,
		CopyFileOffset,
		CopyAbsoluteFileOffset,
		CopyRVA,
		PasteUtf8String,
		PasteUtf8String7BitEncodedLengthPrefix,
		PasteUnicodeString,
		PasteUnicodeString7BitEncodedLengthPrefix,
		PasteBlob,
		ShowAllBytes,
		ShowOnlySelectedBytes,
		Refresh,
		SelectAllBytesBlock,
		MoveToNextValidStartEnd,
		MoveToNextValidStartEndExt,
		MoveToPreviousValidStartEnd,
		MoveToPreviousValidStartEndExt,
		GoToCodeOrStructure,
		FollowFieldValueReference,
		SelectNestedFile,
		SelectFile,
		SelectStructure,
	}
}


namespace dnSpy.Contracts.Command {
	public enum BookmarkIds {
		ShowBookmarkWindow,

		ClearAllBookmarksInDocument,

		ClearBookmarks,

		EnableAllBookmarks,

		EnableBookmark,

		ToggleBookmark,

		NextBookmark,

		PreviousBookmark,

		NextBookmarkInDocument,

		PreviousBookmarkInDocument,

		NextBookmarkWithSameLabel,

		PreviousBookmarkWithSameLabel,
	}
}


namespace dnSpy.Contracts.Command {
	public static class StandardIdsExtensions {
		public static CommandInfo ToCommandInfo(this StandardIds id) => new CommandInfo(CommandConstants.StandardGroup, (int)id);

		public static CommandInfo ToCommandInfo(this StandardIds id, object? arguments) => new CommandInfo(CommandConstants.StandardGroup, (int)id, arguments);
	}
}


namespace dnSpy.Contracts.Command {
	public static class TextEditorIdsExtensions {
		public static CommandInfo ToCommandInfo(this TextEditorIds id) => new CommandInfo(CommandConstants.TextEditorGroup, (int)id);

		public static CommandInfo ToCommandInfo(this TextEditorIds id, object? arguments) => new CommandInfo(CommandConstants.TextEditorGroup, (int)id, arguments);
	}
}


namespace dnSpy.Contracts.Command {
	public static class ReplIdsExtensions {
		public static CommandInfo ToCommandInfo(this ReplIds id) => new CommandInfo(CommandConstants.ReplGroup, (int)id);

		public static CommandInfo ToCommandInfo(this ReplIds id, object? arguments) => new CommandInfo(CommandConstants.ReplGroup, (int)id, arguments);
	}
}


namespace dnSpy.Contracts.Command {
	public static class OutputTextPaneIdsExtensions {
		public static CommandInfo ToCommandInfo(this OutputTextPaneIds id) => new CommandInfo(CommandConstants.OutputTextPaneGroup, (int)id);

		public static CommandInfo ToCommandInfo(this OutputTextPaneIds id, object? arguments) => new CommandInfo(CommandConstants.OutputTextPaneGroup, (int)id, arguments);
	}
}


namespace dnSpy.Contracts.Command {
	static class TextReferenceIdsExtensions {
		public static CommandInfo ToCommandInfo(this TextReferenceIds id) => new CommandInfo(CommandConstants.TextReferenceGroup, (int)id);

		public static CommandInfo ToCommandInfo(this TextReferenceIds id, object? arguments) => new CommandInfo(CommandConstants.TextReferenceGroup, (int)id, arguments);
	}
}


namespace dnSpy.Contracts.Command {
	public static class HexEditorIdsExtensions {
		public static CommandInfo ToCommandInfo(this HexEditorIds id) => new CommandInfo(CommandConstants.HexEditorGroup, (int)id);

		public static CommandInfo ToCommandInfo(this HexEditorIds id, object? arguments) => new CommandInfo(CommandConstants.HexEditorGroup, (int)id, arguments);
	}
}


namespace dnSpy.Contracts.Command {
	static class BookmarkIdsExtensions {
		public static CommandInfo ToCommandInfo(this BookmarkIds id) => new CommandInfo(CommandConstants.BookmarkGroup, (int)id);

		public static CommandInfo ToCommandInfo(this BookmarkIds id, object? arguments) => new CommandInfo(CommandConstants.BookmarkGroup, (int)id, arguments);
	}
}