// GPLv3-compatible lightweight shim for the System.Windows.Forms types referenced by classic
// dnSpy contracts/extensions. The Avalonia rebuild adapts file dialogs through its own services.
using System;

namespace System.Windows.Forms
{
    public enum ColorDepth
    {
        Depth4Bit = 4,
        Depth8Bit = 8,
        Depth16Bit = 16,
        Depth24Bit = 24,
        Depth32Bit = 32,
    }

    public enum DialogResult
    {
        None = 0,
        OK = 1,
        Cancel = 2,
        Abort = 3,
        Retry = 4,
        Ignore = 5,
        Yes = 6,
        No = 7,
    }

    public interface IWin32Window
    {
        IntPtr Handle { get; }
    }

    public class CommonDialog : IDisposable
    {
        /// <summary>Host hook installed by the app compatibility layer to route classic WinForms file/folder dialogs to the Avalonia dialog service.</summary>
        public static Func<CommonDialog, DialogResult>? ShowDialogHandler { get; set; }
        public object? Tag { get; set; }
        public virtual DialogResult ShowDialog()
        {
            var handler = ShowDialogHandler;
            return handler is not null ? handler(this) : DialogResult.Cancel;
        }
        public virtual DialogResult ShowDialog(IWin32Window? owner) => ShowDialog();
        public void Dispose() { }
    }

    public class FileDialog : CommonDialog
    {
        public string FileName { get; set; } = string.Empty;
        public string[] FileNames { get; set; } = Array.Empty<string>();
        public string Filter { get; set; } = string.Empty;
        public int FilterIndex { get; set; } = 1;
        public string InitialDirectory { get; set; } = string.Empty;
        public string DefaultExt { get; set; } = string.Empty;
        public bool RestoreDirectory { get; set; }
        public bool ValidateNames { get; set; } = true;
        public bool CheckFileExists { get; set; } = true;
        public bool CheckPathExists { get; set; } = true;
        public bool Multiselect { get; set; }
        public bool AddExtension { get; set; } = true;
        public bool OverwritePrompt { get; set; } = true;
        public string Title { get; set; } = string.Empty;
    }

    public class OpenFileDialog : FileDialog
    {
        public OpenFileDialog() { }
    }

    public class SaveFileDialog : FileDialog
    {
        public SaveFileDialog() { }
    }

    public class FolderBrowserDialog : CommonDialog
    {
        public string SelectedPath { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool ShowNewFolderButton { get; set; } = true;
    }
}
