using DnSpy.App.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Small editor for a switch instruction's target instruction list.</summary>
public partial class IlSwitchTargetsDialog : Window, INotifyPropertyChanged
{
	private readonly IReadOnlyList<IlInstructionChoice> _allChoices;
	private IlInstructionChoice? _selectedTarget;
	private IlInstructionChoice? _selectedAvailable;

	public IlSwitchTargetsDialog()
	{
		InitializeComponent();
		_allChoices = Array.Empty<IlInstructionChoice>();
		AvailableChoices = Array.Empty<IlInstructionChoice>();
		DataContext = this;
	}

	public IlSwitchTargetsDialog(IReadOnlyList<IlInstructionChoice> choices, IReadOnlyList<int> currentTargetIndices)
		: this()
	{
		_allChoices = choices.Where(c => c.Instruction is not null).ToList();
		AvailableChoices = _allChoices;
		DataContext = this;
		Targets = new ObservableCollection<IlInstructionChoice>();
		foreach (var index in currentTargetIndices)
		{
			var choice = _allChoices.FirstOrDefault(c => c.Instruction?.Index == index);
			if (choice is not null)
				Targets.Add(choice);
		}
		DataContext = this;
		OnPropertyChanged(nameof(Targets));
		OnPropertyChanged(nameof(AvailableChoices));
	}

	public new event PropertyChangedEventHandler? PropertyChanged;

	public ObservableCollection<IlInstructionChoice> Targets { get; private set; } = new();
	public IReadOnlyList<IlInstructionChoice> AvailableChoices { get; private set; }
	public int[]? ResultIndices { get; private set; }

	public IlInstructionChoice? SelectedTarget
	{
		get => _selectedTarget;
		set
		{
			_selectedTarget = value;
			OnPropertyChanged();
		}
	}

	public IlInstructionChoice? SelectedAvailable
	{
		get => _selectedAvailable;
		set
		{
			_selectedAvailable = value;
			OnPropertyChanged();
		}
	}

	public void AddTarget(int instructionIndex)
	{
		var choice = _allChoices.FirstOrDefault(c => c.Instruction?.Index == instructionIndex);
		if (choice is not null)
		{
			Targets.Add(choice);
			OnPropertyChanged(nameof(Targets));
		}
	}

	public void RemoveTargetAt(int targetIndex)
	{
		if (targetIndex >= 0 && targetIndex < Targets.Count)
		{
			Targets.RemoveAt(targetIndex);
			OnPropertyChanged(nameof(Targets));
		}
	}

	private void AddTarget_Click(object? sender, RoutedEventArgs e)
	{
		if (SelectedAvailable is null)
		{
			ErrorText.Text = Localization.T("Choose an instruction to add.");
			return;
		}
		ErrorText.Text = "";
		Targets.Add(SelectedAvailable);
		OnPropertyChanged(nameof(Targets));
	}

	private void RemoveTarget_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: IlInstructionChoice choice })
		{
			Targets.Remove(choice);
			OnPropertyChanged(nameof(Targets));
		}
	}

	private void Ok_Click(object? sender, RoutedEventArgs e)
	{
		ResultIndices = Targets.Where(t => t.Instruction is not null).Select(t => t.Instruction!.Index).ToArray();
		Close(ResultIndices);
	}

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);

	private void OnPropertyChanged([CallerMemberName] string? name = null) =>
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
