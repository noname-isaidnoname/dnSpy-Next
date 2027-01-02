// GPLv3-compatible classic dnSpy MVVM extras (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace dnSpy.Contracts.MVVM
{
    public enum GridViewSortDirection { Default, Ascending, Descending }

    public sealed class GridViewColumnDesc
    {
        public int Id { get; }
        public string Name { get; }
        public bool CanBeSorted { get; set; }
        public bool IsVisible => true;
        public GridViewColumnDesc(int id, string name)
        {
            Id = id;
            Name = name ?? throw new ArgumentNullException(nameof(name));
        }
    }

    public readonly struct GridViewSortedColumn
    {
        public readonly GridViewColumnDesc? Column;
        public readonly GridViewSortDirection Direction;
        public GridViewSortedColumn(GridViewColumnDesc? column, GridViewSortDirection direction)
        {
            Column = column;
            Direction = direction;
        }
        public void Deconstruct(out GridViewColumnDesc? column, out GridViewSortDirection direction)
        {
            column = Column;
            direction = Direction;
        }
    }

    public sealed class GridViewColumnDescs
    {
        private GridViewColumnDesc[] _columns = Array.Empty<GridViewColumnDesc>();
        private GridViewSortedColumn _sortedColumn;
        public GridViewColumnDesc[] Columns
        {
            get => _columns;
            set => _columns = value ?? Array.Empty<GridViewColumnDesc>();
        }
        public GridViewSortedColumn SortedColumn
        {
            get => _sortedColumn;
            set
            {
                if (!_sortedColumn.Equals(value))
                {
                    _sortedColumn = value;
                    SortedColumnChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        public event EventHandler? SortedColumnChanged;
    }

    public interface IGridViewColumnDescsProvider
    {
        GridViewColumnDescs Descs { get; }
    }

    public interface IPickFilename
    {
        string? GetFilename(string? currentFileName, string? defaultExtension, string? filter = null);
        string[] GetFilenames(string? currentFileName, string? defaultExtension, string? filter = null);
    }

    [Export(typeof(IPickFilename))]
    public sealed class PickFilename : IPickFilename
    {
        public string? GetFilename(string? currentFileName, string? defaultExtension, string? filter = null) => null;
        public string[] GetFilenames(string? currentFileName, string? defaultExtension, string? filter = null) => Array.Empty<string>();
    }

    public interface IPickSaveFilename
    {
        string? GetFilename(string? currentFileName, string? defaultExtension, string? filter = null);
    }

    [Export(typeof(IPickSaveFilename))]
    public sealed class PickSaveFilename : IPickSaveFilename
    {
        public string? GetFilename(string? currentFileName, string? extension, string? filter = null) => null;
    }

    public interface IPickDirectory
    {
        string? GetDirectory(string? currentDir = null);
    }

    [Export(typeof(IPickDirectory))]
    public sealed class PickDirectory : IPickDirectory
    {
        public string? GetDirectory(string? currentDir) => null;
    }

    public static class PickFilenameConstants
    {
        public static readonly string ImagesFilter = "Image files|*.png;*.gif;*.bmp;*.dib;*.jpg;*.jpeg;*.jpe;*.jif;*.jfif;*.jfi;*.ico;*.cur|All files (*.*)|*.*";
        public static readonly string StrongNameKeyFilter = "Strong name key files (*.snk)|*.snk|All files (*.*)|*.*";
        public static readonly string AnyFilenameFilter = "All files (*.*)|*.*";
        public static readonly string DotNetExecutableFilter = ".NET executables (*.exe)|*.exe|All files (*.*)|*.*";
        public static readonly string DotNetAssemblyOrModuleFilter = ".NET assemblies and modules (*.exe, *.dll, *.netmodule, *.winmd)|*.exe;*.dll;*.netmodule;*.winmd|All files (*.*)|*.*";
        public static readonly string NetModuleFilter = ".NET netmodules (*.netmodule)|*.netmodule|All files (*.*)|*.*";
        public static readonly string ExecutableFilter = "Executables (*.exe)|*.exe|All files (*.*)|*.*";
        public static readonly string XmlFilenameFilter = "XML files (*.xml)|*.xml|All files (*.*)|*.*";
    }

    public interface IInitializeDataTemplate
    {
        void Initialize(DependencyObject obj);
    }

    public sealed class InitDataTemplateAP
    {
        public static readonly DependencyProperty InitializeProperty = DependencyProperty.RegisterAttached("Initialize", typeof(bool), typeof(InitDataTemplateAP), new UIPropertyMetadata(false, InitializePropertyChangedCallback));
        public static bool GetInitialize(FrameworkElement element) => element.GetValue(InitializeProperty) is bool value && value;
        public static void SetInitialize(FrameworkElement element, bool value) => element.SetValue(InitializeProperty, value);
        private static void InitializePropertyChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement fe && e.NewValue is bool b && b && fe.DataContext is IInitializeDataTemplate init)
                init.Initialize(d);
        }
    }

    public sealed class GridViewColumnSorter
    {
        public static readonly DependencyProperty ColumnProviderProperty = DependencyProperty.RegisterAttached("ColumnProvider", typeof(IGridViewColumnDescsProvider), typeof(GridViewColumnSorter), new UIPropertyMetadata(null));
        public static void SetColumnProvider(FrameworkElement element, IGridViewColumnDescsProvider value) => element.SetValue(ColumnProviderProperty, value);
        public static IGridViewColumnDescsProvider? GetColumnProvider(FrameworkElement element) => element.GetValue(ColumnProviderProperty) as IGridViewColumnDescsProvider;

        public static readonly DependencyProperty GridViewSortDirectionProperty = DependencyProperty.RegisterAttached("GridViewSortDirection", typeof(GridViewSortDirection), typeof(GridViewColumnSorter), new UIPropertyMetadata(GridViewSortDirection.Default));
        public static void SetGridViewSortDirection(System.Windows.Controls.GridViewColumn element, GridViewSortDirection value) => element.SetValue(GridViewSortDirectionProperty, value);
        public static GridViewSortDirection GetGridViewSortDirection(System.Windows.Controls.GridViewColumn element) => element.GetValue(GridViewSortDirectionProperty) is GridViewSortDirection d ? d : GridViewSortDirection.Default;

        public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached("Id", typeof(int), typeof(GridViewColumnSorter), new UIPropertyMetadata(int.MinValue));
        public static void SetId(System.Windows.Controls.GridViewColumn element, int value) => element.SetValue(IdProperty, value);
        public static int GetId(System.Windows.Controls.GridViewColumn element) => element.GetValue(IdProperty) is int v ? v : int.MinValue;
    }

    public sealed class AutomationPeerMemoryLeakWorkaround
    {
        public static readonly DependencyProperty EmptyCountProperty = DependencyProperty.RegisterAttached("EmptyCount", typeof(int), typeof(AutomationPeerMemoryLeakWorkaround), new UIPropertyMetadata(0));
        public static int GetEmptyCount(System.Windows.Controls.ItemsControl element) => element.GetValue(EmptyCountProperty) is int v ? v : 0;
        public static void SetEmptyCount(System.Windows.Controls.ItemsControl element, int value) => element.SetValue(EmptyCountProperty, value);
        public static readonly DependencyProperty InitializeProperty = DependencyProperty.RegisterAttached("Initialize", typeof(bool), typeof(AutomationPeerMemoryLeakWorkaround), new UIPropertyMetadata(false));
        public static bool GetInitialize(System.Windows.Controls.ItemsControl element) => element.GetValue(InitializeProperty) is bool v && v;
        public static void SetInitialize(System.Windows.Controls.ItemsControl element, bool value) => element.SetValue(InitializeProperty, value);
        private static void InitializePropertyChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e) { }
        public static void ClearAll(System.Windows.Controls.ItemsControl itemsControl) { }
    }
}

namespace dnSpy.Contracts.MVVM.Dialogs
{
    public interface IProgress
    {
        CancellationToken Token { get; }
        void SetDescription(string description);
        void SetTotalProgress(double progress);
        void ThrowIfCancellationRequested();
    }

    public interface IProgressTask
    {
        bool IsIndeterminate { get; }
        double ProgressMinimum { get; }
        double ProgressMaximum { get; }
        void Execute(IProgress progress);
    }

    public sealed class ProgressVM : ViewModelBase, IProgress
    {
        private readonly IProgressTask _task;
        private readonly CancellationTokenSource _cts = new();
        private bool _wasCanceled;
        private string? _errorMessage;
        private string? _currentItemDescription;
        private double _totalProgress;
        private bool _hasCompleted;
        public event EventHandler? OnCompleted;
        public ICommand CancelCommand { get; }
        public CancellationToken Token => _cts.Token;
        public bool IsIndeterminate => _task.IsIndeterminate;
        public double ProgressMinimum => _task.ProgressMinimum;
        public double ProgressMaximum => _task.ProgressMaximum;
        public bool CanCancel => !_hasCompleted;
        public bool WasCanceled => _wasCanceled;
        public bool WasError => !string.IsNullOrEmpty(_errorMessage);
        public string? ErrorMessage { get => _errorMessage; set { _errorMessage = value; OnPropertyChanged(); } }
        public string? CurrentItemDescription { get => _currentItemDescription; set { _currentItemDescription = value; OnPropertyChanged(); } }
        public double TotalProgress { get => _totalProgress; set { _totalProgress = value; OnPropertyChanged(); } }
        public bool HasCompleted { get => _hasCompleted; set { _hasCompleted = value; OnPropertyChanged(); } }

        public ProgressVM(System.Windows.Threading.Dispatcher dispatcher, IProgressTask task)
        {
            _task = task ?? throw new ArgumentNullException(nameof(task));
            CancelCommand = new RelayCommand(_ => Cancel(), _ => CanCancel);
        }

        public void Start() => Task.Run(Run);
        private void Run()
        {
            try
            {
                _task.Execute(this);
            }
            catch (OperationCanceledException) { _wasCanceled = true; }
            catch (Exception ex) { _errorMessage = ex.Message; }
            finally
            {
                _hasCompleted = true;
                OnCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        public void Cancel()
        {
            if (CanCancel)
            {
                _wasCanceled = true;
                try { _cts.Cancel(); } catch { }
            }
        }

        public void SetDescription(string description) => CurrentItemDescription = description;
        public void SetTotalProgress(double progress) => TotalProgress = progress;
        public void ThrowIfCancellationRequested() => _cts.Token.ThrowIfCancellationRequested();
    }

    public sealed class ProgressDlg : Window
    {
        public static void Show(IProgressTask task, string title, Window? owner = null)
        {
            if (task is null)
                throw new ArgumentNullException(nameof(task));
            var vm = new ProgressVM(System.Windows.Threading.Dispatcher.CurrentDispatcher, task);
            var done = new ManualResetEventSlim(false);
            vm.OnCompleted += (_, _) => done.Set();
            vm.Start();
            done.Wait();
            if (vm.WasError)
                throw new InvalidOperationException(vm.ErrorMessage ?? "Operation failed");
            if (vm.WasCanceled)
                throw new OperationCanceledException();
        }
    }
}
