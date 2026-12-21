using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class HexViewTests
{
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static Window ShowWindow(Control content, double width = 760, double height = 420)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            Content = content,
        };
        window.Show();
        ForceRender(window);
        return window;
    }

    private static void CloseWindow(Window window)
    {
        try
        {
            window.Close();
        }
        catch
        {
            // The headless host may already have torn the window down.
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static byte[] CapturePng(Window window, string name)
    {
        ForceRender(window);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Directory.CreateDirectory(ArtifactDirectory);
        string path = Path.Combine(ArtifactDirectory, name);
        frame!.Save(path, PngBitmapEncoderOptions.Default);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
        Assert.Equal(0x89, bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        Assert.Equal((byte)'N', bytes[2]);
        Assert.Equal((byte)'G', bytes[3]);
        return bytes;
    }

    private static byte[] CreatePattern(int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = (byte)((i * 31 + 7) & 0xFF);
        return bytes;
    }

    private static string FormatHex(byte[] data, int offset, int count, bool lowerCase = false)
    {
        string format = lowerCase ? "x2" : "X2";
        return string.Join(" ", data.Skip(offset).Take(count).Select(b => b.ToString(format)));
    }

    private static string FormatCStyle(byte[] data, int offset, int count, bool lowerCase = false)
    {
        string format = lowerCase ? "x2" : "X2";
        return string.Join(", ", data.Skip(offset).Take(count).Select(b => "0x" + b.ToString(format)));
    }

    private static string FormatAscii(byte[] data, int offset, int count)
        => new string(data.Skip(offset).Take(count).Select(b => b >= 0x20 && b <= 0x7E ? (char)b : '.').ToArray());

    private static void PressKey(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Loads_Bytes_And_Renders_NonEmpty_Png_For_Themes()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        byte[] data = CreatePattern(4096);
        var view = new HexView
        {
            Width = 760,
            Height = 420,
            Bytes = data,
        };
        var window = ShowWindow(view);
        try
        {
            Assert.NotNull(view.Document);
            Assert.Equal("Bytes", view.Document!.Title);
            Assert.Null(view.Document.Path);
            Assert.Equal(data.Length, view.ByteLength);
            Assert.Equal(data, view.Bytes);
            Assert.Equal(data, view.Data);
            Assert.Equal(16, view.BytesPerRow);
            Assert.True(view.ShowAscii);
            Assert.False(view.LowerCaseHex);
            Assert.Equal(0, view.CaretOffset);
            Assert.Equal(data.Length / 16, view.RowCount);
            Assert.False(view.HasSelection);

            byte[] darkPng = CapturePng(window, "hexview-dark.png");

            ThemeManager.Apply(ThemeKind.Light);
            ForceRender(window);
            Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
            byte[] lightPng = CapturePng(window, "hexview-light.png");

            Assert.False(darkPng.AsSpan().SequenceEqual(lightPng), "Switching themes should change the rendered pixels.");
            Assert.Equal(data, view.Document!.Bytes);
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void HexDocument_Loads_File_With_MemoryMap_And_FilePath_Property()
    {
        string directory = Path.Combine(Path.GetTempPath(), "dnspy-next-hex-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "large-sample.bin");
        byte[] data = CreatePattern(96 * 1024 + 13);
        File.WriteAllBytes(path, data);

        var view = new HexView { Width = 760, Height = 420 };
        try
        {
            using (var document = HexDocument.FromFile(path))
            {
                Assert.Equal("large-sample.bin", document.Title);
                Assert.Equal(Path.GetFullPath(path), document.Path);
                Assert.Equal(data.Length, document.Length);
                Assert.Equal(data.Length, document.ByteCount);
                Assert.Equal(data[0], document[0]);
                Assert.Equal(data[1000], document.ReadByte(1000));
                var slice = new byte[17];
                document.Read(1000, slice);
                Assert.Equal(data.Skip(1000).Take(17).ToArray(), slice);
                Assert.Equal(data, document.Bytes);
            }

            var window = ShowWindow(view);
            try
            {
                view.FilePath = path;
                ForceRender(window);

                Assert.Null(view.LastLoadError);
                Assert.NotNull(view.Document);
                Assert.Equal("large-sample.bin", view.Document!.Title);
                Assert.Equal(Path.GetFullPath(path), view.Document.Path);
                Assert.Equal(data.Length, view.ByteLength);
                Assert.Equal(data, view.Document.Bytes);

                view.GoToOffset(70_000);
                ForceRender(window);
                Assert.Equal(70_000, view.CaretOffset);
                Assert.True(view.VerticalOffset > 0);
                CapturePng(window, "hexview-file.png");

                // Replacing the owned file document releases the memory map.
                view.FilePath = null;
                ForceRender(window);
                Assert.Equal(0, view.ByteLength);
                Assert.NotNull(view.Document);
                Assert.Equal(0, view.Document!.Length);
            }
            finally
            {
                CloseWindow(window);
            }

            string missingPath = Path.Combine(directory, "missing.bin");
            var failedView = new HexView();
            bool loadFailed = false;
            failedView.FileLoadFailed += (_, _) => loadFailed = true;
            failedView.FilePath = missingPath;
            Assert.True(loadFailed);
            Assert.NotNull(failedView.LastLoadError);
            Assert.Equal(0, failedView.ByteLength);
            Assert.Equal("missing.bin", failedView.Document?.Title);

            Assert.Throws<FileNotFoundException>(() => failedView.LoadFile(missingPath));
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void GoToOffset_Scrolls_And_Selection_APIs_Work_On_Large_Data()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        byte[] data = CreatePattern(128 * 1024);
        var view = new HexView
        {
            Width = 760,
            Height = 320,
            Bytes = data,
        };
        var window = ShowWindow(view, 760, 320);
        try
        {
            Assert.Equal(0, view.VerticalOffset);
            Assert.Equal(0, view.CaretOffset);

            long target = 100_003;
            view.GoToOffset(target);
            ForceRender(window);

            Assert.Equal(target, view.CaretOffset);
            Assert.Equal(target, view.SelectedOffset);
            Assert.Equal(target, view.SelectionStartOffset);
            Assert.Equal(target, view.SelectionEndOffset);
            Assert.Equal(0, view.SelectionLength);
            Assert.False(view.HasSelection);
            Assert.True(view.VerticalOffset > 0, "GoToOffset should scroll the target row into view.");
            Point targetPoint = view.GetPointForOffset(target);
            Assert.InRange(targetPoint.Y, 0, view.Bounds.Height - 1);

            view.SelectRange(target, 8);
            Assert.True(view.HasSelection);
            Assert.Equal(8, view.SelectionLength);
            Assert.Equal(target, view.SelectionStartOffset);
            Assert.Equal(target + 7, view.SelectionEndOffset);
            Assert.Equal(target + 7, view.CaretOffset);
            Assert.Equal(FormatHex(data, (int)target, 8), view.GetSelectedHexBytes());
            Assert.Equal(FormatAscii(data, (int)target, 8), view.GetSelectedAscii());
            Assert.Equal(FormatCStyle(data, (int)target, 8), view.GetSelectedCStyleBytes());
            Assert.Equal("new byte[] { " + FormatCStyle(data, (int)target, 8) + " }", view.GetSelectedCSharpByteArray());

            view.LowerCaseHex = true;
            ForceRender(window);
            Assert.Equal(FormatHex(data, (int)target, 8, lowerCase: true), view.GetSelectedHexBytes());
            Assert.Equal(FormatCStyle(data, (int)target, 8, lowerCase: true), view.GetSelectedCStyleBytes());

            view.GoToOffset(-50);
            ForceRender(window);
            Assert.Equal(0, view.CaretOffset);
            Assert.Equal(0, view.VerticalOffset);
            Assert.False(view.HasSelection);

            view.GoToOffset(long.MaxValue);
            ForceRender(window);
            Assert.Equal(data.Length - 1, view.CaretOffset);
            Assert.True(view.VerticalOffset > 0);
            Point lastPoint = view.GetPointForOffset(data.Length - 1);
            Assert.InRange(lastPoint.Y, 0, view.Bounds.Height - 1);

            view.SelectRange(0, 4);
            Assert.True(view.HasSelection);
            Assert.Equal(4, view.SelectionLength);
            view.GoToOffset(64);
            Assert.False(view.HasSelection);
            Assert.Equal(64, view.CaretOffset);

            view.SelectAll();
            Assert.True(view.HasSelection);
            Assert.Equal(0, view.SelectionStartOffset);
            Assert.Equal(data.Length - 1, view.SelectionEndOffset);
            Assert.Equal(data.Length, view.SelectionLength);
            view.ClearSelection();
            Assert.False(view.HasSelection);
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Keyboard_Navigation_And_CtrlC_Copy_Work_On_Large_Data()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        byte[] data = CreatePattern(128 * 1024);
        var view = new HexView
        {
            Width = 760,
            Height = 320,
            Bytes = data,
        };
        string? copied = null;
        view.ClipboardWriter = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };
        var window = ShowWindow(view, 760, 320);
        try
        {
            view.GoToOffset(16);
            ForceRender(window);
            view.Focus();
            Dispatcher.UIThread.RunJobs();

            PressKey(window, Key.Right);
            Assert.Equal(17, view.CaretOffset);
            PressKey(window, Key.Down);
            Assert.Equal(33, view.CaretOffset);
            PressKey(window, Key.Left);
            Assert.Equal(32, view.CaretOffset);
            PressKey(window, Key.Up);
            Assert.Equal(16, view.CaretOffset);

            PressKey(window, Key.End);
            Assert.Equal(31, view.CaretOffset);
            PressKey(window, Key.Home);
            Assert.Equal(16, view.CaretOffset);

            PressKey(window, Key.PageDown);
            long afterPageDown = view.CaretOffset;
            Assert.True(afterPageDown > 32, $"PageDown should move by a viewport of rows (got {afterPageDown}).");
            Assert.True(view.VerticalOffset > 0);
            PressKey(window, Key.PageUp);
            Assert.Equal(16, view.CaretOffset);

            PressKey(window, Key.End, RawInputModifiers.Control);
            Assert.Equal(data.Length - 1, view.CaretOffset);
            Assert.True(view.VerticalOffset > 0);
            PressKey(window, Key.Home, RawInputModifiers.Control);
            Assert.Equal(0, view.CaretOffset);
            Assert.Equal(0, view.VerticalOffset);

            view.GoToOffset(40);
            ForceRender(window);
            PressKey(window, Key.Right, RawInputModifiers.Shift);
            Assert.True(view.HasSelection);
            Assert.Equal(40, view.SelectionStartOffset);
            Assert.Equal(41, view.SelectionEndOffset);
            Assert.Equal(2, view.SelectionLength);
            Assert.Equal(41, view.CaretOffset);

            copied = null;
            PressKey(window, Key.C, RawInputModifiers.Control);
            string expectedHex = FormatHex(data, 40, 2);
            Assert.Equal(expectedHex, copied);
            Assert.Equal(expectedHex, view.GetSelectedHexBytes());
            Assert.Equal(FormatAscii(data, 40, 2), view.GetSelectedAscii());
            Assert.Equal(FormatCStyle(data, 40, 2), view.GetSelectedCStyleBytes());

            copied = null;
            string hexCopy = await view.CopySelectedHexBytesAsync();
            Assert.Equal(expectedHex, hexCopy);
            Assert.Equal(expectedHex, copied);

            copied = null;
            string asciiCopy = await view.CopySelectedAsciiAsync();
            Assert.Equal(FormatAscii(data, 40, 2), asciiCopy);
            Assert.Equal(asciiCopy, copied);

            copied = null;
            string cstyleCopy = await view.CopySelectedCStyleBytesAsync();
            Assert.Equal(FormatCStyle(data, 40, 2), cstyleCopy);
            Assert.Equal(cstyleCopy, copied);

            copied = null;
            string csharpCopy = await view.CopySelectionAsync(HexCopyFormat.CSharpByteArray);
            Assert.Equal(view.GetSelectedCSharpByteArray(), csharpCopy);
            Assert.Equal(csharpCopy, copied);

            PressKey(window, Key.Escape);
            Assert.False(view.HasSelection);
            Assert.Equal(41, view.CaretOffset);

            // Shift+End extends from the anchor to the end of the current row.
            view.GoToOffset(32);
            ForceRender(window);
            view.Focus();
            Dispatcher.UIThread.RunJobs();
            PressKey(window, Key.End, RawInputModifiers.Shift);
            Assert.True(view.HasSelection);
            Assert.Equal(32, view.SelectionStartOffset);
            Assert.Equal(47, view.SelectionEndOffset);
            Assert.Equal(16, view.SelectionLength);
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Pointer_Click_Drag_Selection_And_Ascii_Column_Copy_Work_On_Large_Data()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        byte[] data = CreatePattern(128 * 1024);
        const int textOffset = 0x4000;
        const string sampleText = "Hello, hex!";
        for (int i = 0; i < sampleText.Length; i++)
            data[textOffset + i] = (byte)sampleText[i];

        var view = new HexView
        {
            Width = 760,
            Height = 320,
            Bytes = data,
        };
        var window = ShowWindow(view, 760, 320);
        try
        {
            view.GoToOffset(textOffset);
            ForceRender(window);
            var origin = view.TranslatePoint(new Point(0, 0), window)
                ?? throw new InvalidOperationException("HexView is not in the visual tree.");

            Point start = origin + view.GetPointForOffset(textOffset);
            Point mid = origin + view.GetPointForOffset(textOffset + 5);
            Point end = origin + view.GetPointForOffset(textOffset + sampleText.Length - 1);

            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(mid, RawInputModifiers.LeftMouseButton);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            ForceRender(window);

            Assert.True(view.HasSelection);
            Assert.Equal(textOffset, view.SelectionStartOffset);
            Assert.Equal(textOffset + sampleText.Length - 1, view.SelectionEndOffset);
            Assert.Equal(sampleText.Length, view.SelectionLength);
            Assert.Equal(sampleText, view.GetSelectedAscii());
            Assert.Equal(FormatHex(data, textOffset, sampleText.Length), view.GetSelectedHexBytes());
            Assert.Equal(FormatCStyle(data, textOffset, sampleText.Length), view.GetSelectedCStyleBytes());

            // Dragging in the ASCII column selects the same byte range.
            Point asciiStart = origin + view.GetPointForOffset(textOffset, asciiColumn: true);
            Point asciiEnd = origin + view.GetPointForOffset(textOffset + 4, asciiColumn: true);
            window.MouseDown(asciiStart, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(asciiEnd, RawInputModifiers.LeftMouseButton);
            window.MouseUp(asciiEnd, MouseButton.Left, RawInputModifiers.None);
            ForceRender(window);

            Assert.True(view.HasSelection);
            Assert.Equal(textOffset, view.SelectionStartOffset);
            Assert.Equal(textOffset + 4, view.SelectionEndOffset);
            Assert.Equal("Hello", view.GetSelectedAscii());

            // A plain click clears the selection, places the caret and focuses the viewer.
            Point click = origin + view.GetPointForOffset(textOffset + 2);
            window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
            ForceRender(window);
            Assert.False(view.HasSelection);
            Assert.Equal(textOffset + 2, view.CaretOffset);
            Assert.True(view.IsFocused || view.IsKeyboardFocusWithin);

            PressKey(window, Key.Right);
            Assert.Equal(textOffset + 3, view.CaretOffset);

            // Shift+click extends the selection from the current caret/anchor.
            Point shiftClick = origin + view.GetPointForOffset(textOffset + 6);
            window.MouseDown(shiftClick, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(shiftClick, MouseButton.Left, RawInputModifiers.Shift);
            ForceRender(window);
            Assert.True(view.HasSelection);
            Assert.Equal(textOffset + 3, view.SelectionStartOffset);
            Assert.Equal(textOffset + 6, view.SelectionEndOffset);
            Assert.Equal("lo, ", view.GetSelectedAscii());

            CapturePng(window, "hexview-selection.png");
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void MouseWheel_Scrolls_And_Options_Rerender()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        byte[] data = CreatePattern(128 * 1024);
        var view = new HexView
        {
            Width = 760,
            Height = 320,
            Bytes = data,
        };
        var window = ShowWindow(view, 760, 320);
        try
        {
            Assert.Equal(0, view.VerticalOffset);
            var origin = view.TranslatePoint(new Point(0, 0), window)
                ?? throw new InvalidOperationException("HexView is not in the visual tree.");
            Point wheelPoint = origin + new Point(120, 120);

            window.MouseWheel(wheelPoint, new Vector(0, -3), RawInputModifiers.None);
            ForceRender(window);
            double scrolledDown = view.VerticalOffset;
            Assert.True(scrolledDown > 0, $"Wheel down should scroll the view (offset was {scrolledDown}).");

            window.MouseWheel(wheelPoint, new Vector(0, 3), RawInputModifiers.None);
            ForceRender(window);
            Assert.True(view.VerticalOffset < scrolledDown, "Wheel up should scroll back toward the top.");

            Assert.Equal(data.Length / 16, view.RowCount);
            view.BytesPerRow = 8;
            Assert.Equal(8, view.BytesPerRow);
            Assert.Equal(data.Length / 8, view.RowCount);
            view.BytesPerRow = 32;
            Assert.Equal(32, view.BytesPerRow);
            Assert.Equal(data.Length / 32, view.RowCount);
            view.BytesPerRow = 17;
            Assert.Equal(16, view.BytesPerRow);

            view.BytesPerRow = 8;
            view.ShowAscii = false;
            view.LowerCaseHex = true;
            ForceRender(window);
            CapturePng(window, "hexview-options-8cols-no-ascii.png");

            view.BytesPerRow = 32;
            view.ShowAscii = true;
            ForceRender(window);
            CapturePng(window, "hexview-options-32cols.png");

            view.SelectRange(0, 3);
            Assert.Equal(FormatHex(data, 0, 3, lowerCase: true), view.GetSelectedHexBytes());
            Assert.Equal(FormatCStyle(data, 0, 3, lowerCase: true), view.GetSelectedCStyleBytes());
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }
}
