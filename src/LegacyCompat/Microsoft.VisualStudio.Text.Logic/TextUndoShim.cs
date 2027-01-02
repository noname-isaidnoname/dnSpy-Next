// Undo history contracts for Microsoft.VisualStudio.Text.Logic (15.0.0.0).
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Utilities;

namespace Microsoft.VisualStudio.Text.Operations
{
    public enum TextUndoHistoryState { Idle, Undoing, Redoing }
    public enum TextUndoTransactionCompletionResult { TransactionAdded, TransactionMerged }
    public enum UndoTransactionState { Open, Completed, Canceled, Redoing, Undoing, Undone, Invalid }

    public interface IMergeTextUndoTransactionPolicy
    {
        bool TestCompatiblePolicy(IMergeTextUndoTransactionPolicy other);
        bool CanMerge(ITextUndoTransaction newerTransaction, ITextUndoTransaction olderTransaction);
        void PerformTransactionMerge(ITextUndoTransaction existingTransaction, ITextUndoTransaction newTransaction);
    }

    public interface ITextUndoPrimitive
    {
        ITextUndoTransaction? Parent { get; set; }
        bool CanRedo { get; }
        bool CanUndo { get; }
        void Do();
        void Undo();
        bool CanMerge(ITextUndoPrimitive older);
        ITextUndoPrimitive Merge(ITextUndoPrimitive older);
    }

    public interface ITextUndoTransaction : IDisposable
    {
        string Description { get; set; }
        UndoTransactionState State { get; }
        ITextUndoHistory History { get; }
        IList<ITextUndoPrimitive> UndoPrimitives { get; }
        ITextUndoTransaction? Parent { get; }
        bool CanRedo { get; }
        bool CanUndo { get; }
        IMergeTextUndoTransactionPolicy? MergePolicy { get; set; }
        void Complete();
        void Cancel();
        void AddUndo(ITextUndoPrimitive undo);
        void Do();
        void Undo();
    }

    public interface ITextUndoHistory : IPropertyOwner
    {
        IEnumerable<ITextUndoTransaction> UndoStack { get; }
        IEnumerable<ITextUndoTransaction> RedoStack { get; }
        ITextUndoTransaction? LastUndoTransaction { get; }
        ITextUndoTransaction? LastRedoTransaction { get; }
        bool CanUndo { get; }
        bool CanRedo { get; }
        string? UndoDescription { get; }
        string? RedoDescription { get; }
        ITextUndoTransaction? CurrentTransaction { get; }
        TextUndoHistoryState State { get; }
        event EventHandler<TextUndoRedoEventArgs> UndoRedoHappened;
        event EventHandler<TextUndoTransactionCompletedEventArgs> UndoTransactionCompleted;
        ITextUndoTransaction CreateTransaction(string description);
        void Undo(int count);
        void Redo(int count);
    }

    public class TextUndoRedoEventArgs : EventArgs
    {
        public ITextUndoTransaction Transaction { get; }
        public TextUndoHistoryState State { get; }
        public TextUndoRedoEventArgs(TextUndoHistoryState state, ITextUndoTransaction transaction)
        {
            State = state;
            Transaction = transaction;
        }
    }

    public class TextUndoTransactionCompletedEventArgs : EventArgs
    {
        public ITextUndoTransaction Transaction { get; }
        public TextUndoTransactionCompletionResult Result { get; }
        public TextUndoTransactionCompletedEventArgs(ITextUndoTransaction transaction, TextUndoTransactionCompletionResult result)
        {
            Transaction = transaction;
            Result = result;
        }
    }

    public interface ITextUndoHistoryRegistry
    {
        ITextUndoHistory RegisterHistory(object context);
        ITextUndoHistory? GetHistory(object context);
        bool TryGetHistory(object context, out ITextUndoHistory? history);
        void AttachHistory(object context, ITextUndoHistory history);
        void RemoveHistory(ITextUndoHistory history);
    }

    public interface ITextBufferUndoManager
    {
        ITextBuffer TextBuffer { get; }
        ITextUndoHistory TextBufferUndoHistory { get; }
        void UnregisterUndoHistory();
    }

    public interface ITextBufferUndoManagerProvider
    {
        ITextBufferUndoManager GetTextBufferUndoManager(ITextBuffer textBuffer);
        void RemoveTextBufferUndoManager(ITextBuffer textBuffer);
    }

    public sealed class TextUndoTransaction : ITextUndoTransaction
    {
        private readonly TextUndoHistory history;
        private readonly List<ITextUndoPrimitive> primitives = new();
        public string Description { get; set; }
        public UndoTransactionState State { get; private set; } = UndoTransactionState.Open;
        public ITextUndoHistory History => history;
        public IList<ITextUndoPrimitive> UndoPrimitives => primitives;
        public ITextUndoTransaction? Parent => null;
        public bool CanRedo => primitives.Count > 0;
        public bool CanUndo => primitives.Count > 0;
        public IMergeTextUndoTransactionPolicy? MergePolicy { get; set; }
        public event EventHandler? Completed;

        internal TextUndoTransaction(TextUndoHistory history, string description)
        {
            this.history = history;
            Description = description ?? string.Empty;
        }
        public void AddUndo(ITextUndoPrimitive undo)
        {
            if (State != UndoTransactionState.Open)
                throw new InvalidOperationException();
            if (undo is null) throw new ArgumentNullException(nameof(undo));
            undo.Parent = this;
            primitives.Add(undo);
        }
        public void Do()
        {
            foreach (var p in primitives) p.Do();
        }
        public void Undo()
        {
            for (int i = primitives.Count - 1; i >= 0; i--) primitives[i].Undo();
        }
        public void Complete()
        {
            if (State != UndoTransactionState.Open) return;
            State = UndoTransactionState.Completed;
            history.AddCompletedTransaction(this);
            Completed?.Invoke(this, EventArgs.Empty);
        }
        public void Cancel()
        {
            if (State != UndoTransactionState.Open) return;
            State = UndoTransactionState.Canceled;
            Completed?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose() => Complete();
    }

    public sealed class TextUndoHistory : ITextUndoHistory
    {
        private readonly List<ITextUndoTransaction> undoStack = new();
        private readonly List<ITextUndoTransaction> redoStack = new();
        private TextUndoTransaction? current;
        public PropertyCollection Properties { get; } = new PropertyCollection();
        public IEnumerable<ITextUndoTransaction> UndoStack => undoStack;
        public IEnumerable<ITextUndoTransaction> RedoStack => redoStack;
        public ITextUndoTransaction? LastUndoTransaction => undoStack.Count == 0 ? null : undoStack[undoStack.Count - 1];
        public ITextUndoTransaction? LastRedoTransaction => redoStack.Count == 0 ? null : redoStack[redoStack.Count - 1];
        public bool CanUndo => undoStack.Count > 0;
        public bool CanRedo => redoStack.Count > 0;
        public string? UndoDescription => LastUndoTransaction?.Description;
        public string? RedoDescription => LastRedoTransaction?.Description;
        public ITextUndoTransaction? CurrentTransaction => current;
        public TextUndoHistoryState State { get; private set; } = TextUndoHistoryState.Idle;
        public event EventHandler<TextUndoRedoEventArgs>? UndoRedoHappened;
        public event EventHandler<TextUndoTransactionCompletedEventArgs>? UndoTransactionCompleted;

        public ITextUndoTransaction CreateTransaction(string description)
        {
            if (current is not null)
                throw new InvalidOperationException("A transaction is already open.");
            current = new TextUndoTransaction(this, description);
            return current;
        }

        internal void AddCompletedTransaction(TextUndoTransaction transaction)
        {
            if (ReferenceEquals(current, transaction))
                current = null;
            if (transaction.UndoPrimitives.Count > 0)
            {
                undoStack.Add(transaction);
                redoStack.Clear();
            }
            UndoTransactionCompleted?.Invoke(this, new TextUndoTransactionCompletedEventArgs(transaction, TextUndoTransactionCompletionResult.TransactionAdded));
        }

        public void Undo(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            State = TextUndoHistoryState.Undoing;
            try
            {
                while (count-- > 0 && undoStack.Count > 0)
                {
                    var tx = undoStack[undoStack.Count - 1];
                    undoStack.RemoveAt(undoStack.Count - 1);
                    if (tx is TextUndoTransaction tut) tut.Undo();
                    redoStack.Add(tx);
                    UndoRedoHappened?.Invoke(this, new TextUndoRedoEventArgs(TextUndoHistoryState.Undoing, tx));
                }
            }
            finally { State = TextUndoHistoryState.Idle; }
        }

        public void Redo(int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            State = TextUndoHistoryState.Redoing;
            try
            {
                while (count-- > 0 && redoStack.Count > 0)
                {
                    var tx = redoStack[redoStack.Count - 1];
                    redoStack.RemoveAt(redoStack.Count - 1);
                    foreach (var p in tx.UndoPrimitives) p.Do();
                    undoStack.Add(tx);
                    UndoRedoHappened?.Invoke(this, new TextUndoRedoEventArgs(TextUndoHistoryState.Redoing, tx));
                }
            }
            finally { State = TextUndoHistoryState.Idle; }
        }
    }
}
