using DnSpy.App.Services;

namespace DnSpy.App.ViewModels;

/// <summary>Baseline SaveHexOptionsVM: target filename for saving a modified hex document.</summary>
public sealed class SaveHexOptionsViewModel : ObservableObject
{
	private readonly IFileDialogService? _dialogs;
	private string _fileName;
	private string? _error;

	public SaveHexOptionsViewModel(CodeDocumentViewModel doc, IFileDialogService? dialogs = null)
	{
		ArgumentNullException.ThrowIfNull(doc);
		_dialogs = dialogs;
		var hex = doc.HexDocument;
		_fileName = !string.IsNullOrEmpty(hex?.Path) ? hex!.Path : doc.Title;
		OriginalFileName = _fileName;
	}

	public string OriginalFileName { get; }
	public string FileName
	{
		get => _fileName;
		set { if (SetProperty(ref _fileName, value ?? string.Empty)) NotifyValidation(); }
	}
	public string? ErrorMessage
	{
		get
		{
			if (string.IsNullOrWhiteSpace(_fileName))
				return Localization.T("Missing filename");
			try
			{
				var full = Path.GetFullPath(_fileName.Trim());
				if (Directory.Exists(full))
					return Localization.T("Filename points to a directory.");
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				return Localization.T("Invalid filename.");
			}
			return null;
		}
	}
	public bool HasError => ErrorMessage is not null;
	public bool CanSave => !HasError;

	public void SetError(string? error)
	{
		_error = error;
		OnPropertyChanged(nameof(OperationError));
		OnPropertyChanged(nameof(DisplayError));
	}
	public string? OperationError => _error;
	public string? DisplayError => ErrorMessage ?? _error;
	public bool HasDisplayError => !string.IsNullOrEmpty(DisplayError);

	public async Task PickFileNameAsync()
	{
		if (_dialogs is null)
			return;
		var suggested = string.IsNullOrWhiteSpace(FileName) ? "module.bin" : Path.GetFileName(FileName);
		var ext = Path.GetExtension(suggested);
		var picked = await _dialogs.PickSaveFileAsync(Localization.T("Save Hex"), suggested, string.IsNullOrEmpty(ext) ? ".bin" : ext);
		if (!string.IsNullOrWhiteSpace(picked))
			FileName = picked;
	}

	private void NotifyValidation()
	{
		OnPropertyChanged(nameof(ErrorMessage));
		OnPropertyChanged(nameof(HasError));
		OnPropertyChanged(nameof(CanSave));
		OnPropertyChanged(nameof(DisplayError));
		OnPropertyChanged(nameof(HasDisplayError));
	}
}
