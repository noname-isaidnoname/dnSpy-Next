// GPLv3-compatible classic dnSpy contracts (subset adapted from dnSpy, Copyright (C) 2014-2019 de4dot@gmail.com).
// Only the members needed by classic extensions and the reflection-based compatibility host are kept;
// old binaries implementing these interfaces still satisfy this subset.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using dnlib.DotNet;

namespace dnSpy.Contracts.Text
{
    public enum TextColor
    {
        Text, Operator, Punctuation, Number, Comment, Keyword, String, VerbatimString,
        Char, Namespace, Type, SealedType, StaticType, Delegate, Enum, Interface,
        ValueType, Module, TypeGenericParameter, MethodGenericParameter, InstanceMethod, StaticMethod, ExtensionMethod, InstanceField,
        EnumField, LiteralField, StaticField, InstanceEvent, StaticEvent, InstanceProperty, StaticProperty, Local,
        Parameter, PreprocessorKeyword, PreprocessorText, Label, OpCode, ILDirective, ILModule, ExcludedCode,
        XmlDocCommentAttributeName, XmlDocCommentAttributeQuotes, XmlDocCommentAttributeValue, XmlDocCommentCDataSection, XmlDocCommentComment, XmlDocCommentDelimiter, XmlDocCommentEntityReference, XmlDocCommentName,
        XmlDocCommentProcessingInstruction, XmlDocCommentText, XmlLiteralAttributeName, XmlLiteralAttributeQuotes, XmlLiteralAttributeValue, XmlLiteralCDataSection, XmlLiteralComment, XmlLiteralDelimiter,
        XmlLiteralEmbeddedExpression, XmlLiteralEntityReference, XmlLiteralName, XmlLiteralProcessingInstruction, XmlLiteralText, XmlAttribute, XmlAttributeQuotes, XmlAttributeValue,
        XmlCDataSection, XmlComment, XmlDelimiter, XmlKeyword, XmlName, XmlProcessingInstruction, XmlText, XamlAttribute,
        XamlAttributeQuotes, XamlAttributeValue, XamlCDataSection, XamlComment, XamlDelimiter, XamlKeyword, XamlMarkupExtensionClass, XamlMarkupExtensionParameterName,
        XamlMarkupExtensionParameterValue, XamlName, XamlProcessingInstruction, XamlText, XmlDocToolTipHeader, Assembly, AssemblyExe, AssemblyModule,
        DirectoryPart, FileNameNoExtension, FileExtension, Error, ToStringEval, ReplPrompt1, ReplPrompt2, ReplOutputText,
        ReplScriptOutputText, Black, Blue, Cyan, DarkBlue, DarkCyan, DarkGray, DarkGreen,
        DarkMagenta, DarkRed, DarkYellow, Gray, Green, Magenta, Red, White,
        Yellow, InvBlack, InvBlue, InvCyan, InvDarkBlue, InvDarkCyan, InvDarkGray, InvDarkGreen,
        InvDarkMagenta, InvDarkRed, InvDarkYellow, InvGray, InvGreen, InvMagenta, InvRed, InvWhite,
        InvYellow, DebugLogExceptionHandled, DebugLogExceptionUnhandled, DebugLogStepFiltering, DebugLogLoadModule, DebugLogUnloadModule, DebugLogExitProcess, DebugLogExitThread,
        DebugLogProgramOutput, DebugLogMDA, DebugLogTimestamp, LineNumber, ReplLineNumberInput1, ReplLineNumberInput2, ReplLineNumberOutput, VisibleWhitespace,
        SelectedText, InactiveSelectedText, HighlightedReference, HighlightedWrittenReference, HighlightedDefinition, CurrentStatement, CurrentStatementMarker, CallReturn,
        CallReturnMarker, ActiveStatementMarker, BreakpointStatement, BreakpointStatementMarker, SelectedBreakpointStatementMarker, DisabledBreakpointStatementMarker, CurrentLine, CurrentLineNoFocus,
        HexText, HexOffset, HexByte0, HexByte1, HexByteError, HexAscii, HexCaret, HexInactiveCaret,
        HexSelection, GlyphMargin, BraceMatching, LineSeparator, FindMatchHighlightMarker, BlockStructureNamespace, BlockStructureType, BlockStructureModule,
        BlockStructureValueType, BlockStructureInterface, BlockStructureMethod, BlockStructureAccessor, BlockStructureAnonymousMethod, BlockStructureConstructor, BlockStructureDestructor, BlockStructureOperator,
        BlockStructureConditional, BlockStructureLoop, BlockStructureProperty, BlockStructureEvent, BlockStructureTry, BlockStructureCatch, BlockStructureFilter, BlockStructureFinally,
        BlockStructureFault, BlockStructureLock, BlockStructureUsing, BlockStructureFixed, BlockStructureSwitch, BlockStructureCase, BlockStructureLocalFunction, BlockStructureOther,
        BlockStructureXml, BlockStructureXaml, CompletionMatchHighlight, CompletionSuffix, SignatureHelpDocumentation, SignatureHelpCurrentParameter, SignatureHelpParameter, SignatureHelpParameterDocumentation,
        Url, HexPeDosHeader, HexPeFileHeader, HexPeOptionalHeader32, HexPeOptionalHeader64, HexPeSection, HexPeSectionName, HexCor20Header,
        HexStorageSignature, HexStorageHeader, HexStorageStream, HexStorageStreamName, HexStorageStreamNameInvalid, HexTablesStream, HexTableName, DocumentListMatchHighlight,
        GacMatchHighlight, AppSettingsTreeViewNodeMatchHighlight, AppSettingsTextMatchHighlight, HexCurrentLine, HexCurrentLineNoFocus, HexInactiveSelectedText, HexColumnLine0, HexColumnLine1,
        HexColumnLineGroup0, HexColumnLineGroup1, HexHighlightedValuesColumn, HexHighlightedAsciiColumn, HexGlyphMargin, HexCurrentValueCell, HexCurrentAsciiCell, OutputWindowText,
        HexFindMatchHighlightMarker, HexToolTipServiceField0, HexToolTipServiceField1, HexToolTipServiceCurrentField, ListFindMatchHighlight, AdvancedBreakpointStatement, AdvancedBreakpointStatementMarker, SelectedAdvancedBreakpointStatementMarker,
        DisabledAdvancedBreakpointStatement, DisabledAdvancedBreakpointStatementMarker, SelectedDisabledAdvancedBreakpointStatementMarker, BreakpointWarningStatement, BreakpointWarningStatementMarker, SelectedBreakpointWarningStatementMarker, BreakpointErrorStatement, BreakpointErrorStatementMarker,
        SelectedBreakpointErrorStatementMarker, AdvancedBreakpointWarningStatement, AdvancedBreakpointWarningStatementMarker, SelectedAdvancedBreakpointWarningStatementMarker, AdvancedBreakpointErrorStatement, AdvancedBreakpointErrorStatementMarker, SelectedAdvancedBreakpointErrorStatementMarker, TracepointStatement,
        TracepointStatementMarker, SelectedTracepointStatementMarker, DisabledTracepointStatement, DisabledTracepointStatementMarker, SelectedDisabledTracepointStatementMarker, AdvancedTracepointStatement, AdvancedTracepointStatementMarker, SelectedAdvancedTracepointStatementMarker,
        DisabledAdvancedTracepointStatement, DisabledAdvancedTracepointStatementMarker, SelectedDisabledAdvancedTracepointStatementMarker, TracepointWarningStatement, TracepointWarningStatementMarker, SelectedTracepointWarningStatementMarker, TracepointErrorStatement, TracepointErrorStatementMarker,
        SelectedTracepointErrorStatementMarker, AdvancedTracepointWarningStatement, AdvancedTracepointWarningStatementMarker, SelectedAdvancedTracepointWarningStatementMarker, AdvancedTracepointErrorStatement, AdvancedTracepointErrorStatementMarker, SelectedAdvancedTracepointErrorStatementMarker, BookmarkName,
        ActiveBookmarkName, DebugLogTrace, DebugLogExtensionMessage, DebuggerValueChangedHighlight, DebugExceptionName, DebugStowedExceptionName, DebugReturnValueName, DebugVariableName,
        DebugObjectIdName, DebuggerDisplayAttributeEval, DebuggerNoStringQuotesEval, DebugViewPropertyName, AsmComment, AsmDirective, AsmPrefix, AsmMnemonic,
        AsmKeyword, AsmOperator, AsmPunctuation, AsmNumber, AsmRegister, AsmSelectorValue, AsmLabelAddress, AsmFunctionAddress,
        AsmLabel, AsmFunction, AsmData, AsmAddress, AsmHexBytes,
        Last,
    }

    public static class BoxedTextColor
    {
        public static readonly object Text = TextColor.Text;
        public static readonly object Operator = TextColor.Operator;
        public static readonly object Punctuation = TextColor.Punctuation;
        public static readonly object Number = TextColor.Number;
        public static readonly object Comment = TextColor.Comment;
        public static readonly object Keyword = TextColor.Keyword;
        public static readonly object String = TextColor.String;
        public static readonly object VerbatimString = TextColor.VerbatimString;
        public static readonly object Char = TextColor.Char;
        public static readonly object Namespace = TextColor.Namespace;
        public static readonly object Type = TextColor.Type;
        public static readonly object SealedType = TextColor.SealedType;
        public static readonly object StaticType = TextColor.StaticType;
        public static readonly object Delegate = TextColor.Delegate;
        public static readonly object Enum = TextColor.Enum;
        public static readonly object Interface = TextColor.Interface;
        public static readonly object ValueType = TextColor.ValueType;
        public static readonly object Module = TextColor.Module;
        public static readonly object InstanceMethod = TextColor.InstanceMethod;
        public static readonly object StaticMethod = TextColor.StaticMethod;
        public static readonly object ExtensionMethod = TextColor.ExtensionMethod;
        public static readonly object InstanceField = TextColor.InstanceField;
        public static readonly object EnumField = TextColor.EnumField;
        public static readonly object LiteralField = TextColor.LiteralField;
        public static readonly object StaticField = TextColor.StaticField;
        public static readonly object InstanceEvent = TextColor.InstanceEvent;
        public static readonly object StaticEvent = TextColor.StaticEvent;
        public static readonly object InstanceProperty = TextColor.InstanceProperty;
        public static readonly object StaticProperty = TextColor.StaticProperty;
        public static readonly object Local = TextColor.Local;
        public static readonly object Parameter = TextColor.Parameter;
        public static readonly object PreprocessorKeyword = TextColor.PreprocessorKeyword;
        public static readonly object PreprocessorText = TextColor.PreprocessorText;
        public static readonly object Label = TextColor.Label;
        public static readonly object Assembly = TextColor.Assembly;
        public static readonly object AssemblyExe = TextColor.AssemblyExe;
        public static readonly object AssemblyModule = TextColor.AssemblyModule;
        public static readonly object Error = TextColor.Error;
        public static readonly object Black = TextColor.Black;
        public static readonly object Blue = TextColor.Blue;
        public static readonly object Cyan = TextColor.Cyan;
        public static readonly object DarkBlue = TextColor.DarkBlue;
        public static readonly object Gray = TextColor.Gray;
        public static readonly object Green = TextColor.Green;
        public static readonly object Magenta = TextColor.Magenta;
        public static readonly object Red = TextColor.Red;
        public static readonly object White = TextColor.White;
        public static readonly object Yellow = TextColor.Yellow;
        public static readonly object TypeGenericParameter = TextColor.TypeGenericParameter;
        public static readonly object MethodGenericParameter = TextColor.MethodGenericParameter;
        public static readonly object OpCode = TextColor.OpCode;
        public static readonly object ILDirective = TextColor.ILDirective;
        public static readonly object ILModule = TextColor.ILModule;
        public static readonly object ExcludedCode = TextColor.ExcludedCode;
        public static readonly object XmlDocCommentAttributeName = TextColor.XmlDocCommentAttributeName;
        public static readonly object XmlDocCommentAttributeQuotes = TextColor.XmlDocCommentAttributeQuotes;
        public static readonly object XmlDocCommentAttributeValue = TextColor.XmlDocCommentAttributeValue;
        public static readonly object XmlDocCommentCDataSection = TextColor.XmlDocCommentCDataSection;
        public static readonly object XmlDocCommentComment = TextColor.XmlDocCommentComment;
        public static readonly object XmlDocCommentDelimiter = TextColor.XmlDocCommentDelimiter;
        public static readonly object XmlDocCommentEntityReference = TextColor.XmlDocCommentEntityReference;
        public static readonly object XmlDocCommentName = TextColor.XmlDocCommentName;
        public static readonly object XmlDocCommentProcessingInstruction = TextColor.XmlDocCommentProcessingInstruction;
        public static readonly object XmlDocCommentText = TextColor.XmlDocCommentText;
        public static readonly object XmlLiteralAttributeName = TextColor.XmlLiteralAttributeName;
        public static readonly object XmlLiteralAttributeQuotes = TextColor.XmlLiteralAttributeQuotes;
        public static readonly object XmlLiteralAttributeValue = TextColor.XmlLiteralAttributeValue;
        public static readonly object XmlLiteralCDataSection = TextColor.XmlLiteralCDataSection;
        public static readonly object XmlLiteralComment = TextColor.XmlLiteralComment;
        public static readonly object XmlLiteralDelimiter = TextColor.XmlLiteralDelimiter;
        public static readonly object XmlLiteralEmbeddedExpression = TextColor.XmlLiteralEmbeddedExpression;
        public static readonly object XmlLiteralEntityReference = TextColor.XmlLiteralEntityReference;
        public static readonly object XmlLiteralName = TextColor.XmlLiteralName;
        public static readonly object XmlLiteralProcessingInstruction = TextColor.XmlLiteralProcessingInstruction;
        public static readonly object XmlLiteralText = TextColor.XmlLiteralText;
        public static readonly object XmlAttribute = TextColor.XmlAttribute;
        public static readonly object XmlAttributeQuotes = TextColor.XmlAttributeQuotes;
        public static readonly object XmlAttributeValue = TextColor.XmlAttributeValue;
        public static readonly object XmlCDataSection = TextColor.XmlCDataSection;
        public static readonly object XmlComment = TextColor.XmlComment;
        public static readonly object XmlDelimiter = TextColor.XmlDelimiter;
        public static readonly object XmlKeyword = TextColor.XmlKeyword;
        public static readonly object XmlName = TextColor.XmlName;
        public static readonly object XmlProcessingInstruction = TextColor.XmlProcessingInstruction;
        public static readonly object XmlText = TextColor.XmlText;
        public static readonly object XamlAttribute = TextColor.XamlAttribute;
        public static readonly object XamlAttributeQuotes = TextColor.XamlAttributeQuotes;
        public static readonly object XamlAttributeValue = TextColor.XamlAttributeValue;
        public static readonly object XamlCDataSection = TextColor.XamlCDataSection;
        public static readonly object XamlComment = TextColor.XamlComment;
        public static readonly object XamlDelimiter = TextColor.XamlDelimiter;
        public static readonly object XamlKeyword = TextColor.XamlKeyword;
        public static readonly object XamlMarkupExtensionClass = TextColor.XamlMarkupExtensionClass;
        public static readonly object XamlMarkupExtensionParameterName = TextColor.XamlMarkupExtensionParameterName;
        public static readonly object XamlMarkupExtensionParameterValue = TextColor.XamlMarkupExtensionParameterValue;
        public static readonly object XamlName = TextColor.XamlName;
        public static readonly object XamlProcessingInstruction = TextColor.XamlProcessingInstruction;
        public static readonly object XamlText = TextColor.XamlText;
        public static readonly object XmlDocToolTipHeader = TextColor.XmlDocToolTipHeader;
        public static readonly object DirectoryPart = TextColor.DirectoryPart;
        public static readonly object FileNameNoExtension = TextColor.FileNameNoExtension;
        public static readonly object FileExtension = TextColor.FileExtension;
        public static readonly object ToStringEval = TextColor.ToStringEval;
        public static readonly object ReplPrompt1 = TextColor.ReplPrompt1;
        public static readonly object ReplPrompt2 = TextColor.ReplPrompt2;
        public static readonly object ReplOutputText = TextColor.ReplOutputText;
        public static readonly object ReplScriptOutputText = TextColor.ReplScriptOutputText;
        public static readonly object DarkCyan = TextColor.DarkCyan;
        public static readonly object DarkGray = TextColor.DarkGray;
        public static readonly object DarkGreen = TextColor.DarkGreen;
        public static readonly object DarkMagenta = TextColor.DarkMagenta;
        public static readonly object DarkRed = TextColor.DarkRed;
        public static readonly object DarkYellow = TextColor.DarkYellow;
        public static readonly object InvBlack = TextColor.InvBlack;
        public static readonly object InvBlue = TextColor.InvBlue;
        public static readonly object InvCyan = TextColor.InvCyan;
        public static readonly object InvDarkBlue = TextColor.InvDarkBlue;
        public static readonly object InvDarkCyan = TextColor.InvDarkCyan;
        public static readonly object InvDarkGray = TextColor.InvDarkGray;
        public static readonly object InvDarkGreen = TextColor.InvDarkGreen;
        public static readonly object InvDarkMagenta = TextColor.InvDarkMagenta;
        public static readonly object InvDarkRed = TextColor.InvDarkRed;
        public static readonly object InvDarkYellow = TextColor.InvDarkYellow;
        public static readonly object InvGray = TextColor.InvGray;
        public static readonly object InvGreen = TextColor.InvGreen;
        public static readonly object InvMagenta = TextColor.InvMagenta;
        public static readonly object InvRed = TextColor.InvRed;
        public static readonly object InvWhite = TextColor.InvWhite;
        public static readonly object InvYellow = TextColor.InvYellow;
        public static readonly object DebugLogExceptionHandled = TextColor.DebugLogExceptionHandled;
        public static readonly object DebugLogExceptionUnhandled = TextColor.DebugLogExceptionUnhandled;
        public static readonly object DebugLogStepFiltering = TextColor.DebugLogStepFiltering;
        public static readonly object DebugLogLoadModule = TextColor.DebugLogLoadModule;
        public static readonly object DebugLogUnloadModule = TextColor.DebugLogUnloadModule;
        public static readonly object DebugLogExitProcess = TextColor.DebugLogExitProcess;
        public static readonly object DebugLogExitThread = TextColor.DebugLogExitThread;
        public static readonly object DebugLogProgramOutput = TextColor.DebugLogProgramOutput;
        public static readonly object DebugLogMDA = TextColor.DebugLogMDA;
        public static readonly object DebugLogTimestamp = TextColor.DebugLogTimestamp;
        public static readonly object LineNumber = TextColor.LineNumber;
        public static readonly object ReplLineNumberInput1 = TextColor.ReplLineNumberInput1;
        public static readonly object ReplLineNumberInput2 = TextColor.ReplLineNumberInput2;
        public static readonly object ReplLineNumberOutput = TextColor.ReplLineNumberOutput;
        public static readonly object VisibleWhitespace = TextColor.VisibleWhitespace;
        public static readonly object SelectedText = TextColor.SelectedText;
        public static readonly object InactiveSelectedText = TextColor.InactiveSelectedText;
        public static readonly object HighlightedReference = TextColor.HighlightedReference;
        public static readonly object HighlightedWrittenReference = TextColor.HighlightedWrittenReference;
        public static readonly object HighlightedDefinition = TextColor.HighlightedDefinition;
        public static readonly object CurrentStatement = TextColor.CurrentStatement;
        public static readonly object CurrentStatementMarker = TextColor.CurrentStatementMarker;
        public static readonly object CallReturn = TextColor.CallReturn;
        public static readonly object CallReturnMarker = TextColor.CallReturnMarker;
        public static readonly object ActiveStatementMarker = TextColor.ActiveStatementMarker;
        public static readonly object BreakpointStatement = TextColor.BreakpointStatement;
        public static readonly object BreakpointStatementMarker = TextColor.BreakpointStatementMarker;
        public static readonly object SelectedBreakpointStatementMarker = TextColor.SelectedBreakpointStatementMarker;
        public static readonly object DisabledBreakpointStatementMarker = TextColor.DisabledBreakpointStatementMarker;
        public static readonly object CurrentLine = TextColor.CurrentLine;
        public static readonly object CurrentLineNoFocus = TextColor.CurrentLineNoFocus;
        public static readonly object HexText = TextColor.HexText;
        public static readonly object HexOffset = TextColor.HexOffset;
        public static readonly object HexByte0 = TextColor.HexByte0;
        public static readonly object HexByte1 = TextColor.HexByte1;
        public static readonly object HexByteError = TextColor.HexByteError;
        public static readonly object HexAscii = TextColor.HexAscii;
        public static readonly object HexCaret = TextColor.HexCaret;
        public static readonly object HexInactiveCaret = TextColor.HexInactiveCaret;
        public static readonly object HexSelection = TextColor.HexSelection;
        public static readonly object GlyphMargin = TextColor.GlyphMargin;
        public static readonly object BraceMatching = TextColor.BraceMatching;
        public static readonly object LineSeparator = TextColor.LineSeparator;
        public static readonly object FindMatchHighlightMarker = TextColor.FindMatchHighlightMarker;
        public static readonly object BlockStructureNamespace = TextColor.BlockStructureNamespace;
        public static readonly object BlockStructureType = TextColor.BlockStructureType;
        public static readonly object BlockStructureModule = TextColor.BlockStructureModule;
        public static readonly object BlockStructureValueType = TextColor.BlockStructureValueType;
        public static readonly object BlockStructureInterface = TextColor.BlockStructureInterface;
        public static readonly object BlockStructureMethod = TextColor.BlockStructureMethod;
        public static readonly object BlockStructureAccessor = TextColor.BlockStructureAccessor;
        public static readonly object BlockStructureAnonymousMethod = TextColor.BlockStructureAnonymousMethod;
        public static readonly object BlockStructureConstructor = TextColor.BlockStructureConstructor;
        public static readonly object BlockStructureDestructor = TextColor.BlockStructureDestructor;
        public static readonly object BlockStructureOperator = TextColor.BlockStructureOperator;
        public static readonly object BlockStructureConditional = TextColor.BlockStructureConditional;
        public static readonly object BlockStructureLoop = TextColor.BlockStructureLoop;
        public static readonly object BlockStructureProperty = TextColor.BlockStructureProperty;
        public static readonly object BlockStructureEvent = TextColor.BlockStructureEvent;
        public static readonly object BlockStructureTry = TextColor.BlockStructureTry;
        public static readonly object BlockStructureCatch = TextColor.BlockStructureCatch;
        public static readonly object BlockStructureFilter = TextColor.BlockStructureFilter;
        public static readonly object BlockStructureFinally = TextColor.BlockStructureFinally;
        public static readonly object BlockStructureFault = TextColor.BlockStructureFault;
        public static readonly object BlockStructureLock = TextColor.BlockStructureLock;
        public static readonly object BlockStructureUsing = TextColor.BlockStructureUsing;
        public static readonly object BlockStructureFixed = TextColor.BlockStructureFixed;
        public static readonly object BlockStructureSwitch = TextColor.BlockStructureSwitch;
        public static readonly object BlockStructureCase = TextColor.BlockStructureCase;
        public static readonly object BlockStructureLocalFunction = TextColor.BlockStructureLocalFunction;
        public static readonly object BlockStructureOther = TextColor.BlockStructureOther;
        public static readonly object BlockStructureXml = TextColor.BlockStructureXml;
        public static readonly object BlockStructureXaml = TextColor.BlockStructureXaml;
        public static readonly object CompletionMatchHighlight = TextColor.CompletionMatchHighlight;
        public static readonly object CompletionSuffix = TextColor.CompletionSuffix;
        public static readonly object SignatureHelpDocumentation = TextColor.SignatureHelpDocumentation;
        public static readonly object SignatureHelpCurrentParameter = TextColor.SignatureHelpCurrentParameter;
        public static readonly object SignatureHelpParameter = TextColor.SignatureHelpParameter;
        public static readonly object SignatureHelpParameterDocumentation = TextColor.SignatureHelpParameterDocumentation;
        public static readonly object Url = TextColor.Url;
        public static readonly object HexPeDosHeader = TextColor.HexPeDosHeader;
        public static readonly object HexPeFileHeader = TextColor.HexPeFileHeader;
        public static readonly object HexPeOptionalHeader32 = TextColor.HexPeOptionalHeader32;
        public static readonly object HexPeOptionalHeader64 = TextColor.HexPeOptionalHeader64;
        public static readonly object HexPeSection = TextColor.HexPeSection;
        public static readonly object HexPeSectionName = TextColor.HexPeSectionName;
        public static readonly object HexCor20Header = TextColor.HexCor20Header;
        public static readonly object HexStorageSignature = TextColor.HexStorageSignature;
        public static readonly object HexStorageHeader = TextColor.HexStorageHeader;
        public static readonly object HexStorageStream = TextColor.HexStorageStream;
        public static readonly object HexStorageStreamName = TextColor.HexStorageStreamName;
        public static readonly object HexStorageStreamNameInvalid = TextColor.HexStorageStreamNameInvalid;
        public static readonly object HexTablesStream = TextColor.HexTablesStream;
        public static readonly object HexTableName = TextColor.HexTableName;
        public static readonly object DocumentListMatchHighlight = TextColor.DocumentListMatchHighlight;
        public static readonly object GacMatchHighlight = TextColor.GacMatchHighlight;
        public static readonly object AppSettingsTreeViewNodeMatchHighlight = TextColor.AppSettingsTreeViewNodeMatchHighlight;
        public static readonly object AppSettingsTextMatchHighlight = TextColor.AppSettingsTextMatchHighlight;
        public static readonly object HexCurrentLine = TextColor.HexCurrentLine;
        public static readonly object HexCurrentLineNoFocus = TextColor.HexCurrentLineNoFocus;
        public static readonly object HexInactiveSelectedText = TextColor.HexInactiveSelectedText;
        public static readonly object HexColumnLine0 = TextColor.HexColumnLine0;
        public static readonly object HexColumnLine1 = TextColor.HexColumnLine1;
        public static readonly object HexColumnLineGroup0 = TextColor.HexColumnLineGroup0;
        public static readonly object HexColumnLineGroup1 = TextColor.HexColumnLineGroup1;
        public static readonly object HexHighlightedValuesColumn = TextColor.HexHighlightedValuesColumn;
        public static readonly object HexHighlightedAsciiColumn = TextColor.HexHighlightedAsciiColumn;
        public static readonly object HexGlyphMargin = TextColor.HexGlyphMargin;
        public static readonly object HexCurrentValueCell = TextColor.HexCurrentValueCell;
        public static readonly object HexCurrentAsciiCell = TextColor.HexCurrentAsciiCell;
        public static readonly object OutputWindowText = TextColor.OutputWindowText;
        public static readonly object HexFindMatchHighlightMarker = TextColor.HexFindMatchHighlightMarker;
        public static readonly object HexToolTipServiceField0 = TextColor.HexToolTipServiceField0;
        public static readonly object HexToolTipServiceField1 = TextColor.HexToolTipServiceField1;
        public static readonly object HexToolTipServiceCurrentField = TextColor.HexToolTipServiceCurrentField;
        public static readonly object ListFindMatchHighlight = TextColor.ListFindMatchHighlight;
        public static readonly object AdvancedBreakpointStatement = TextColor.AdvancedBreakpointStatement;
        public static readonly object AdvancedBreakpointStatementMarker = TextColor.AdvancedBreakpointStatementMarker;
        public static readonly object SelectedAdvancedBreakpointStatementMarker = TextColor.SelectedAdvancedBreakpointStatementMarker;
        public static readonly object DisabledAdvancedBreakpointStatement = TextColor.DisabledAdvancedBreakpointStatement;
        public static readonly object DisabledAdvancedBreakpointStatementMarker = TextColor.DisabledAdvancedBreakpointStatementMarker;
        public static readonly object SelectedDisabledAdvancedBreakpointStatementMarker = TextColor.SelectedDisabledAdvancedBreakpointStatementMarker;
        public static readonly object BreakpointWarningStatement = TextColor.BreakpointWarningStatement;
        public static readonly object BreakpointWarningStatementMarker = TextColor.BreakpointWarningStatementMarker;
        public static readonly object SelectedBreakpointWarningStatementMarker = TextColor.SelectedBreakpointWarningStatementMarker;
        public static readonly object BreakpointErrorStatement = TextColor.BreakpointErrorStatement;
        public static readonly object BreakpointErrorStatementMarker = TextColor.BreakpointErrorStatementMarker;
        public static readonly object SelectedBreakpointErrorStatementMarker = TextColor.SelectedBreakpointErrorStatementMarker;
        public static readonly object AdvancedBreakpointWarningStatement = TextColor.AdvancedBreakpointWarningStatement;
        public static readonly object AdvancedBreakpointWarningStatementMarker = TextColor.AdvancedBreakpointWarningStatementMarker;
        public static readonly object SelectedAdvancedBreakpointWarningStatementMarker = TextColor.SelectedAdvancedBreakpointWarningStatementMarker;
        public static readonly object AdvancedBreakpointErrorStatement = TextColor.AdvancedBreakpointErrorStatement;
        public static readonly object AdvancedBreakpointErrorStatementMarker = TextColor.AdvancedBreakpointErrorStatementMarker;
        public static readonly object SelectedAdvancedBreakpointErrorStatementMarker = TextColor.SelectedAdvancedBreakpointErrorStatementMarker;
        public static readonly object TracepointStatement = TextColor.TracepointStatement;
        public static readonly object TracepointStatementMarker = TextColor.TracepointStatementMarker;
        public static readonly object SelectedTracepointStatementMarker = TextColor.SelectedTracepointStatementMarker;
        public static readonly object DisabledTracepointStatement = TextColor.DisabledTracepointStatement;
        public static readonly object DisabledTracepointStatementMarker = TextColor.DisabledTracepointStatementMarker;
        public static readonly object SelectedDisabledTracepointStatementMarker = TextColor.SelectedDisabledTracepointStatementMarker;
        public static readonly object AdvancedTracepointStatement = TextColor.AdvancedTracepointStatement;
        public static readonly object AdvancedTracepointStatementMarker = TextColor.AdvancedTracepointStatementMarker;
        public static readonly object SelectedAdvancedTracepointStatementMarker = TextColor.SelectedAdvancedTracepointStatementMarker;
        public static readonly object DisabledAdvancedTracepointStatement = TextColor.DisabledAdvancedTracepointStatement;
        public static readonly object DisabledAdvancedTracepointStatementMarker = TextColor.DisabledAdvancedTracepointStatementMarker;
        public static readonly object SelectedDisabledAdvancedTracepointStatementMarker = TextColor.SelectedDisabledAdvancedTracepointStatementMarker;
        public static readonly object TracepointWarningStatement = TextColor.TracepointWarningStatement;
        public static readonly object TracepointWarningStatementMarker = TextColor.TracepointWarningStatementMarker;
        public static readonly object SelectedTracepointWarningStatementMarker = TextColor.SelectedTracepointWarningStatementMarker;
        public static readonly object TracepointErrorStatement = TextColor.TracepointErrorStatement;
        public static readonly object TracepointErrorStatementMarker = TextColor.TracepointErrorStatementMarker;
        public static readonly object SelectedTracepointErrorStatementMarker = TextColor.SelectedTracepointErrorStatementMarker;
        public static readonly object AdvancedTracepointWarningStatement = TextColor.AdvancedTracepointWarningStatement;
        public static readonly object AdvancedTracepointWarningStatementMarker = TextColor.AdvancedTracepointWarningStatementMarker;
        public static readonly object SelectedAdvancedTracepointWarningStatementMarker = TextColor.SelectedAdvancedTracepointWarningStatementMarker;
        public static readonly object AdvancedTracepointErrorStatement = TextColor.AdvancedTracepointErrorStatement;
        public static readonly object AdvancedTracepointErrorStatementMarker = TextColor.AdvancedTracepointErrorStatementMarker;
        public static readonly object SelectedAdvancedTracepointErrorStatementMarker = TextColor.SelectedAdvancedTracepointErrorStatementMarker;
        public static readonly object BookmarkName = TextColor.BookmarkName;
        public static readonly object ActiveBookmarkName = TextColor.ActiveBookmarkName;
        public static readonly object DebugLogTrace = TextColor.DebugLogTrace;
        public static readonly object DebugLogExtensionMessage = TextColor.DebugLogExtensionMessage;
        public static readonly object DebuggerValueChangedHighlight = TextColor.DebuggerValueChangedHighlight;
        public static readonly object DebugExceptionName = TextColor.DebugExceptionName;
        public static readonly object DebugStowedExceptionName = TextColor.DebugStowedExceptionName;
        public static readonly object DebugReturnValueName = TextColor.DebugReturnValueName;
        public static readonly object DebugVariableName = TextColor.DebugVariableName;
        public static readonly object DebugObjectIdName = TextColor.DebugObjectIdName;
        public static readonly object DebuggerDisplayAttributeEval = TextColor.DebuggerDisplayAttributeEval;
        public static readonly object DebuggerNoStringQuotesEval = TextColor.DebuggerNoStringQuotesEval;
        public static readonly object DebugViewPropertyName = TextColor.DebugViewPropertyName;
        public static readonly object AsmComment = TextColor.AsmComment;
        public static readonly object AsmDirective = TextColor.AsmDirective;
        public static readonly object AsmPrefix = TextColor.AsmPrefix;
        public static readonly object AsmMnemonic = TextColor.AsmMnemonic;
        public static readonly object AsmKeyword = TextColor.AsmKeyword;
        public static readonly object AsmOperator = TextColor.AsmOperator;
        public static readonly object AsmPunctuation = TextColor.AsmPunctuation;
        public static readonly object AsmNumber = TextColor.AsmNumber;
        public static readonly object AsmRegister = TextColor.AsmRegister;
        public static readonly object AsmSelectorValue = TextColor.AsmSelectorValue;
        public static readonly object AsmLabelAddress = TextColor.AsmLabelAddress;
        public static readonly object AsmFunctionAddress = TextColor.AsmFunctionAddress;
        public static readonly object AsmLabel = TextColor.AsmLabel;
        public static readonly object AsmFunction = TextColor.AsmFunction;
        public static readonly object AsmData = TextColor.AsmData;
        public static readonly object AsmAddress = TextColor.AsmAddress;
        public static readonly object AsmHexBytes = TextColor.AsmHexBytes;

        private static readonly object[] boxedColors = new object[(int)TextColor.Last]
        {
            Text,
            Operator,
            Punctuation,
            Number,
            Comment,
            Keyword,
            String,
            VerbatimString,
            Char,
            Namespace,
            Type,
            SealedType,
            StaticType,
            Delegate,
            Enum,
            Interface,
            ValueType,
            Module,
            TypeGenericParameter,
            MethodGenericParameter,
            InstanceMethod,
            StaticMethod,
            ExtensionMethod,
            InstanceField,
            EnumField,
            LiteralField,
            StaticField,
            InstanceEvent,
            StaticEvent,
            InstanceProperty,
            StaticProperty,
            Local,
            Parameter,
            PreprocessorKeyword,
            PreprocessorText,
            Label,
            OpCode,
            ILDirective,
            ILModule,
            ExcludedCode,
            XmlDocCommentAttributeName,
            XmlDocCommentAttributeQuotes,
            XmlDocCommentAttributeValue,
            XmlDocCommentCDataSection,
            XmlDocCommentComment,
            XmlDocCommentDelimiter,
            XmlDocCommentEntityReference,
            XmlDocCommentName,
            XmlDocCommentProcessingInstruction,
            XmlDocCommentText,
            XmlLiteralAttributeName,
            XmlLiteralAttributeQuotes,
            XmlLiteralAttributeValue,
            XmlLiteralCDataSection,
            XmlLiteralComment,
            XmlLiteralDelimiter,
            XmlLiteralEmbeddedExpression,
            XmlLiteralEntityReference,
            XmlLiteralName,
            XmlLiteralProcessingInstruction,
            XmlLiteralText,
            XmlAttribute,
            XmlAttributeQuotes,
            XmlAttributeValue,
            XmlCDataSection,
            XmlComment,
            XmlDelimiter,
            XmlKeyword,
            XmlName,
            XmlProcessingInstruction,
            XmlText,
            XamlAttribute,
            XamlAttributeQuotes,
            XamlAttributeValue,
            XamlCDataSection,
            XamlComment,
            XamlDelimiter,
            XamlKeyword,
            XamlMarkupExtensionClass,
            XamlMarkupExtensionParameterName,
            XamlMarkupExtensionParameterValue,
            XamlName,
            XamlProcessingInstruction,
            XamlText,
            XmlDocToolTipHeader,
            Assembly,
            AssemblyExe,
            AssemblyModule,
            DirectoryPart,
            FileNameNoExtension,
            FileExtension,
            Error,
            ToStringEval,
            ReplPrompt1,
            ReplPrompt2,
            ReplOutputText,
            ReplScriptOutputText,
            Black,
            Blue,
            Cyan,
            DarkBlue,
            DarkCyan,
            DarkGray,
            DarkGreen,
            DarkMagenta,
            DarkRed,
            DarkYellow,
            Gray,
            Green,
            Magenta,
            Red,
            White,
            Yellow,
            InvBlack,
            InvBlue,
            InvCyan,
            InvDarkBlue,
            InvDarkCyan,
            InvDarkGray,
            InvDarkGreen,
            InvDarkMagenta,
            InvDarkRed,
            InvDarkYellow,
            InvGray,
            InvGreen,
            InvMagenta,
            InvRed,
            InvWhite,
            InvYellow,
            DebugLogExceptionHandled,
            DebugLogExceptionUnhandled,
            DebugLogStepFiltering,
            DebugLogLoadModule,
            DebugLogUnloadModule,
            DebugLogExitProcess,
            DebugLogExitThread,
            DebugLogProgramOutput,
            DebugLogMDA,
            DebugLogTimestamp,
            LineNumber,
            ReplLineNumberInput1,
            ReplLineNumberInput2,
            ReplLineNumberOutput,
            VisibleWhitespace,
            SelectedText,
            InactiveSelectedText,
            HighlightedReference,
            HighlightedWrittenReference,
            HighlightedDefinition,
            CurrentStatement,
            CurrentStatementMarker,
            CallReturn,
            CallReturnMarker,
            ActiveStatementMarker,
            BreakpointStatement,
            BreakpointStatementMarker,
            SelectedBreakpointStatementMarker,
            DisabledBreakpointStatementMarker,
            CurrentLine,
            CurrentLineNoFocus,
            HexText,
            HexOffset,
            HexByte0,
            HexByte1,
            HexByteError,
            HexAscii,
            HexCaret,
            HexInactiveCaret,
            HexSelection,
            GlyphMargin,
            BraceMatching,
            LineSeparator,
            FindMatchHighlightMarker,
            BlockStructureNamespace,
            BlockStructureType,
            BlockStructureModule,
            BlockStructureValueType,
            BlockStructureInterface,
            BlockStructureMethod,
            BlockStructureAccessor,
            BlockStructureAnonymousMethod,
            BlockStructureConstructor,
            BlockStructureDestructor,
            BlockStructureOperator,
            BlockStructureConditional,
            BlockStructureLoop,
            BlockStructureProperty,
            BlockStructureEvent,
            BlockStructureTry,
            BlockStructureCatch,
            BlockStructureFilter,
            BlockStructureFinally,
            BlockStructureFault,
            BlockStructureLock,
            BlockStructureUsing,
            BlockStructureFixed,
            BlockStructureSwitch,
            BlockStructureCase,
            BlockStructureLocalFunction,
            BlockStructureOther,
            BlockStructureXml,
            BlockStructureXaml,
            CompletionMatchHighlight,
            CompletionSuffix,
            SignatureHelpDocumentation,
            SignatureHelpCurrentParameter,
            SignatureHelpParameter,
            SignatureHelpParameterDocumentation,
            Url,
            HexPeDosHeader,
            HexPeFileHeader,
            HexPeOptionalHeader32,
            HexPeOptionalHeader64,
            HexPeSection,
            HexPeSectionName,
            HexCor20Header,
            HexStorageSignature,
            HexStorageHeader,
            HexStorageStream,
            HexStorageStreamName,
            HexStorageStreamNameInvalid,
            HexTablesStream,
            HexTableName,
            DocumentListMatchHighlight,
            GacMatchHighlight,
            AppSettingsTreeViewNodeMatchHighlight,
            AppSettingsTextMatchHighlight,
            HexCurrentLine,
            HexCurrentLineNoFocus,
            HexInactiveSelectedText,
            HexColumnLine0,
            HexColumnLine1,
            HexColumnLineGroup0,
            HexColumnLineGroup1,
            HexHighlightedValuesColumn,
            HexHighlightedAsciiColumn,
            HexGlyphMargin,
            HexCurrentValueCell,
            HexCurrentAsciiCell,
            OutputWindowText,
            HexFindMatchHighlightMarker,
            HexToolTipServiceField0,
            HexToolTipServiceField1,
            HexToolTipServiceCurrentField,
            ListFindMatchHighlight,
            AdvancedBreakpointStatement,
            AdvancedBreakpointStatementMarker,
            SelectedAdvancedBreakpointStatementMarker,
            DisabledAdvancedBreakpointStatement,
            DisabledAdvancedBreakpointStatementMarker,
            SelectedDisabledAdvancedBreakpointStatementMarker,
            BreakpointWarningStatement,
            BreakpointWarningStatementMarker,
            SelectedBreakpointWarningStatementMarker,
            BreakpointErrorStatement,
            BreakpointErrorStatementMarker,
            SelectedBreakpointErrorStatementMarker,
            AdvancedBreakpointWarningStatement,
            AdvancedBreakpointWarningStatementMarker,
            SelectedAdvancedBreakpointWarningStatementMarker,
            AdvancedBreakpointErrorStatement,
            AdvancedBreakpointErrorStatementMarker,
            SelectedAdvancedBreakpointErrorStatementMarker,
            TracepointStatement,
            TracepointStatementMarker,
            SelectedTracepointStatementMarker,
            DisabledTracepointStatement,
            DisabledTracepointStatementMarker,
            SelectedDisabledTracepointStatementMarker,
            AdvancedTracepointStatement,
            AdvancedTracepointStatementMarker,
            SelectedAdvancedTracepointStatementMarker,
            DisabledAdvancedTracepointStatement,
            DisabledAdvancedTracepointStatementMarker,
            SelectedDisabledAdvancedTracepointStatementMarker,
            TracepointWarningStatement,
            TracepointWarningStatementMarker,
            SelectedTracepointWarningStatementMarker,
            TracepointErrorStatement,
            TracepointErrorStatementMarker,
            SelectedTracepointErrorStatementMarker,
            AdvancedTracepointWarningStatement,
            AdvancedTracepointWarningStatementMarker,
            SelectedAdvancedTracepointWarningStatementMarker,
            AdvancedTracepointErrorStatement,
            AdvancedTracepointErrorStatementMarker,
            SelectedAdvancedTracepointErrorStatementMarker,
            BookmarkName,
            ActiveBookmarkName,
            DebugLogTrace,
            DebugLogExtensionMessage,
            DebuggerValueChangedHighlight,
            DebugExceptionName,
            DebugStowedExceptionName,
            DebugReturnValueName,
            DebugVariableName,
            DebugObjectIdName,
            DebuggerDisplayAttributeEval,
            DebuggerNoStringQuotesEval,
            DebugViewPropertyName,
            AsmComment,
            AsmDirective,
            AsmPrefix,
            AsmMnemonic,
            AsmKeyword,
            AsmOperator,
            AsmPunctuation,
            AsmNumber,
            AsmRegister,
            AsmSelectorValue,
            AsmLabelAddress,
            AsmFunctionAddress,
            AsmLabel,
            AsmFunction,
            AsmData,
            AsmAddress,
            AsmHexBytes,
        };
        public static object Box(this TextColor color)
        {
            int index = (int)color;
            if ((uint)index < (uint)boxedColors.Length)
                return boxedColors[index];
            return Text;
        }

    }

    public interface ITextColorWriter
    {
        void Write(object color, string? text) { if (color is TextColor tc) Write(tc, text); else throw new NotSupportedException(); }
        void Write(TextColor color, string? text) { if (color.Box() is var boxed && !ReferenceEquals(boxed, color)) Write(boxed, text); else throw new NotSupportedException(); }
    }

    public static class TextColorWriterExtensions
    {
        public static void Write(this ITextColorWriter writer, string? text) => writer.Write(BoxedTextColor.Text, text);
        public static void WriteLine(this ITextColorWriter writer, string? text) { writer.Write(BoxedTextColor.Text, text); writer.Write(BoxedTextColor.Text, Environment.NewLine); }
        public static void WriteLine(this ITextColorWriter writer) => writer.Write(BoxedTextColor.Text, Environment.NewLine);
    }

    public sealed class StringBuilderTextColorOutput : ITextColorWriter, System.Text.ITextWriter
    {
        private readonly System.Text.StringBuilder _sb = new();
        public void Write(object color, string? text) => _sb.Append(text);
        public void Write(TextColor color, string? text) => _sb.Append(text);
        public override string ToString() => _sb.ToString();
    }
}

namespace System.Text
{
    // marker interface used only by some classic helpers; intentionally minimal
    public interface ITextWriter { }
}

namespace dnSpy.Contracts.MVVM
{
    public abstract class ViewModelBase : INotifyPropertyChanged, IDataErrorInfo
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string propName = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        protected void OnPropertyChanged(PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, e);
        string IDataErrorInfo.Error => throw new NotImplementedException();
        string IDataErrorInfo.this[string columnName] => Verify(columnName) ?? string.Empty;
        public virtual bool HasError => false;
        protected virtual string? Verify(string columnName) => string.Empty;
        protected void HasErrorUpdated() => OnPropertyChanged(nameof(HasError));
    }
}

namespace dnSpy.Contracts.Decompiler
{
    public interface IDecompilerProvider
    {
        IEnumerable<IDecompiler> Create();
    }

    public interface IDecompilerOption
    {
        Guid Guid { get; }
        string? Name { get; }
        string? Description { get; }
        Type Type { get; }
        object Value { get; set; }
    }

    public abstract class DecompilerSettingsBase
    {
        public abstract DecompilerSettingsBase Clone();
        public abstract int Version { get; }
        public abstract event EventHandler? VersionChanged;
        public abstract IEnumerable<IDecompilerOption> Options { get; }
        public IDecompilerOption? TryGetOption(Guid guid)
        {
            foreach (var option in Options)
                if (option.Guid == guid)
                    return option;
            return null;
        }
        public IDecompilerOption? TryGetOption(string name)
        {
            foreach (var option in Options)
                if (string.Equals(option.Name, name, StringComparison.Ordinal))
                    return option;
            return null;
        }
        public bool GetBoolean(Guid guid) => TryGetOption(guid)?.Value as bool? ?? false;
        public bool GetBoolean(string name) => TryGetOption(name)?.Value as bool? ?? false;
    }

    public abstract class MetadataTextColorProvider
    {
        public virtual object GetColor(TypeDef? type)
        {
            if (type is null)
                return dnSpy.Contracts.Text.BoxedTextColor.Text;
            if (type.IsInterface) return dnSpy.Contracts.Text.BoxedTextColor.Interface;
            if (type.IsEnum) return dnSpy.Contracts.Text.BoxedTextColor.Enum;
            if (type.IsValueType) return dnSpy.Contracts.Text.BoxedTextColor.ValueType;
            if (type.IsDelegate) return dnSpy.Contracts.Text.BoxedTextColor.Delegate;
            if (type.IsSealed && type.IsAbstract) return dnSpy.Contracts.Text.BoxedTextColor.StaticType;
            if (type.IsSealed) return dnSpy.Contracts.Text.BoxedTextColor.SealedType;
            return dnSpy.Contracts.Text.BoxedTextColor.Type;
        }
        public virtual object GetColor(TypeRef? type)
        {
            if (type is null)
                return dnSpy.Contracts.Text.BoxedTextColor.Text;
            return GetColor(type.Resolve());
        }
        public virtual object GetColor(IMemberRef? memberRef)
        {
            if (memberRef is null)
                return dnSpy.Contracts.Text.BoxedTextColor.Text;
            if (memberRef.IsField)
            {
                var fd = ((IField)memberRef).ResolveFieldDef();
                if (fd is null) return dnSpy.Contracts.Text.BoxedTextColor.InstanceField;
                if (fd.DeclaringType?.IsEnum == true) return dnSpy.Contracts.Text.BoxedTextColor.EnumField;
                if (fd.IsLiteral) return dnSpy.Contracts.Text.BoxedTextColor.LiteralField;
                if (fd.IsStatic) return dnSpy.Contracts.Text.BoxedTextColor.StaticField;
                return dnSpy.Contracts.Text.BoxedTextColor.InstanceField;
            }
            if (memberRef.IsMethod)
            {
                var mr = (IMethod)memberRef;
                if (mr.MethodSig is null) return dnSpy.Contracts.Text.BoxedTextColor.InstanceMethod;
                var md = mr.ResolveMethodDef();
                if (md is not null && md.IsConstructor) return GetColor(md.DeclaringType);
                if (!mr.MethodSig.HasThis) return dnSpy.Contracts.Text.BoxedTextColor.StaticMethod;
                return dnSpy.Contracts.Text.BoxedTextColor.InstanceMethod;
            }
            if (memberRef.IsPropertyDef)
            {
                var p = (PropertyDef)memberRef;
                return GetColor(p.GetMethod ?? p.SetMethod, dnSpy.Contracts.Text.BoxedTextColor.StaticProperty, dnSpy.Contracts.Text.BoxedTextColor.InstanceProperty);
            }
            if (memberRef.IsEventDef)
            {
                var e = (EventDef)memberRef;
                return GetColor(e.AddMethod ?? e.RemoveMethod ?? e.InvokeMethod, dnSpy.Contracts.Text.BoxedTextColor.StaticEvent, dnSpy.Contracts.Text.BoxedTextColor.InstanceEvent);
            }
            if (memberRef is TypeDef td) return GetColor(td);
            if (memberRef is TypeRef tr) return GetColor(tr);
            return dnSpy.Contracts.Text.BoxedTextColor.Type;
        }
        private static object GetColor(IMethod? method, object staticColor, object instanceColor)
        {
            if (method is null || method.MethodSig is null)
                return instanceColor;
            return method.MethodSig.HasThis ? instanceColor : staticColor;
        }
        public virtual object GetColor(GenericSig? genericSig) => dnSpy.Contracts.Text.BoxedTextColor.TypeGenericParameter;
        public virtual object GetColor(GenericParam? genericParam) => dnSpy.Contracts.Text.BoxedTextColor.TypeGenericParameter;
        public virtual object GetColor(ExportedType? exportedType) => dnSpy.Contracts.Text.BoxedTextColor.Type;
        public virtual object GetColor(TypeSig? typeSig) => dnSpy.Contracts.Text.BoxedTextColor.Type;
        public virtual object GetColor(object? obj)
        {
            if (obj is IMemberRef mr) return GetColor(mr);
            if (obj is IField field) return GetColor((IMemberRef?)field);
            if (obj is IMethod method) return GetColor((IMemberRef?)method);
            if (obj is ITypeDefOrRef td) return GetColor(td as TypeDef) is var c && c is not null ? c : dnSpy.Contracts.Text.BoxedTextColor.Type;
            return dnSpy.Contracts.Text.BoxedTextColor.Text;
        }
    }

    [Flags]
    public enum DecompilerReferenceFlags
    {
        None = 0,
        Definition = 0x00000001,
        Local = 0x00000002,
        IsWrite = 0x00000004,
        Hidden = 0x00000008,
        NoFollow = 0x00000010,
        IsDefinition = Definition,
        IsLocal = Local,
    }

    public interface IDecompilerOutput
    {
        int Length { get; }
        int NextPosition { get; }
        void IncreaseIndent();
        void DecreaseIndent();
        void WriteLine();
        void Write(string text, object color);
        void Write(string text, int index, int length, object color);
        void Write(string text, object? reference, DecompilerReferenceFlags flags, object color);
        void Write(string text, int index, int length, object? reference, DecompilerReferenceFlags flags, object color);
        void AddCustomData<TData>(string id, TData data);
        bool UsesCustomData { get; }
    }

    public class DecompilationContext
    {
        public System.Threading.CancellationToken CancellationToken { get; set; } = System.Threading.CancellationToken.None;
        public Func<MethodDef, bool> IsBodyModified { get; set; } = _ => false;
        public Func<IDisposable>? GetDisableAssemblyLoad { get; set; }
        public bool CalculateILSpans { get; set; }
        public bool AsyncMethodBodyDecompilation { get; set; }
        private readonly Dictionary<Type, object> _cache = new();
        public T GetOrCreate<T>() where T : class, new()
        {
            lock (_cache)
            {
                if (_cache.TryGetValue(typeof(T), out var obj))
                    return (T)obj;
                var res = new T();
                _cache[typeof(T)] = res;
                return res;
            }
        }
        public T GetOrCreate<T>(Func<T> creator) where T : class
        {
            lock (_cache)
            {
                if (_cache.TryGetValue(typeof(T), out var obj))
                    return (T)obj;
                var res = creator();
                _cache[typeof(T)] = res;
                return res;
            }
        }
    }

    [Flags]
    public enum FormatterOptions
    {
        ShowModuleNames = 0x1,
        ShowParameterTypes = 0x2,
        ShowParameterNames = 0x4,
        ShowDeclaringTypes = 0x8,
        ShowReturnTypes = 0x10,
        ShowFieldTypes = 0x20,
        ShowNamespaces = 0x40,
        ShowIntrinsicTypeKeywords = 0x80,
        UseDecimal = 0x100,
        ShowTokens = 0x200,
        ShowArrayValueSizes = 0x400,
        ShowFieldLiteralValues = 0x800,
        ShowParameterLiteralValues = 0x1000,
        DigitSeparators = 0x2000,
        Default = ShowParameterTypes | ShowParameterNames | ShowDeclaringTypes | ShowReturnTypes |
                  ShowFieldTypes | ShowIntrinsicTypeKeywords | ShowFieldLiteralValues,
    }

    public interface IDecompiler
    {
        DecompilerSettingsBase Settings { get; }
        MetadataTextColorProvider MetadataTextColorProvider { get; }
        string ContentTypeString { get; }
        string GenericNameUI { get; }
        string UniqueNameUI { get; }
        double OrderUI { get; }
        Guid GenericGuid { get; }
        Guid UniqueGuid { get; }
        string FileExtension { get; }
        string? ProjectFileExtension { get; }
        void WriteName(dnSpy.Contracts.Text.ITextColorWriter output, TypeDef type);
        void WriteName(dnSpy.Contracts.Text.ITextColorWriter output, PropertyDef property, bool? isIndexer);
        void WriteType(dnSpy.Contracts.Text.ITextColorWriter output, ITypeDefOrRef? type, bool includeNamespace, IHasCustomAttribute? customAttributeProvider = null);
        void Decompile(MethodDef method, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(PropertyDef property, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(FieldDef field, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(EventDef ev, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(TypeDef type, IDecompilerOutput output, DecompilationContext ctx);
        void DecompileNamespace(string @namespace, IEnumerable<TypeDef> types, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(AssemblyDef asm, IDecompilerOutput output, DecompilationContext ctx);
        void Decompile(ModuleDef mod, IDecompilerOutput output, DecompilationContext ctx);
        void WriteToolTip(dnSpy.Contracts.Text.ITextColorWriter output, IMemberRef member, IHasCustomAttribute? typeAttributes);
        void WriteNamespaceToolTip(dnSpy.Contracts.Text.ITextColorWriter output, string? @namespace);
        void Write(dnSpy.Contracts.Text.ITextColorWriter output, IMemberRef member, FormatterOptions flags);
        bool ShowMember(IMemberRef member);
        bool CanDecompile(DecompilationType decompilationType) => false;
        void Decompile(DecompilationType decompilationType, object data) => throw new NotSupportedException();
        void WriteCommentBegin(IDecompilerOutput output, bool addSpace) => output.Write(addSpace ? "// " : "//", dnSpy.Contracts.Text.BoxedTextColor.Comment);
        void WriteCommentEnd(IDecompilerOutput output, bool addSpace) { }
    }

    public static class DecompilerConstants
    {
        public static readonly double CSHARP_ILSPY_ORDERUI = 0;
        public static readonly double VISUALBASIC_ILSPY_ORDERUI = 100;
        public static readonly double IL_ILSPY_ORDERUI = 200;
        public static readonly double IL_WITH_CSHARP_ILSPY_ORDERUI = 300;
        public static readonly double CSHARP_ILSPY_DEBUG_ORDERUI = 10000;
        public static readonly double ILAST_ILSPY_DEBUG_ORDERUI = 20000;
        public static readonly Guid LANGUAGE_ILAST_ILSPY = new("CA52A515-12AE-4182-BC88-81ED037C3D32");
        public static readonly Guid LANGUAGE_IL_WITH_CSHARP_ILSPY = new("CA52A515-12AE-4182-BC88-81ED037C3D32");
        public static readonly string GENERIC_NAMEUI_IL = "IL";
        public static readonly string GENERIC_NAMEUI_CSHARP = "C#";
        public static readonly string GENERIC_NAMEUI_VISUALBASIC = "Visual Basic";
        public static readonly string GENERIC_NAMEUI_IL_WITH_CSHARP = "IL with C#";
        public static readonly Guid LANGUAGE_IL = new("9EF276FD-3293-42A4-B48A-1D6A69086B3D");
        public static readonly Guid LANGUAGE_IL_ILSPY = new("A4F35508-691F-4BD0-B74D-D5D5D1D0E8E6");
        public static readonly Guid LANGUAGE_CSHARP = new("F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0");
        public static readonly Guid LANGUAGE_CSHARP_ILSPY = new("4162DADA-67C3-4DE4-A5F3-6552C8353ECE");
        public static readonly Guid LANGUAGE_VISUALBASIC = new("B6849618-8239-4FBB-8DFF-D45EB023C193");
        public static readonly Guid LANGUAGE_VISUALBASIC_ILSPY = new("BBA40092-76B2-4184-8E81-0F1E3ED14E72");
    }

    public static class DecompilerExtensionMethods
    {
        public static void WriteCommentLine(this IDecompiler self, IDecompilerOutput output, string comment)
        {
            self.WriteCommentBegin(output, true);
            output.Write(comment, dnSpy.Contracts.Text.BoxedTextColor.Comment);
            self.WriteCommentEnd(output, true);
            output.WriteLine();
        }
    }
}
