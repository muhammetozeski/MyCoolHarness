#if WINDOWS
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;
using Windows.Win32.UI.WindowsAndMessaging;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Implements native Win32 file/folder pickers, clipboard text/image IO, primary-screen PNG capture, and guarded URL launching.</summary>
public static class NativeDesktopDialogs
{
    const bool IsLogEnabled = true;
    const uint CfDib = 8;
    const uint BiBitfields = 3;
    const int BitmapFileHeaderBytes = 14;
    const int ErrorCancelledHResult = unchecked((int)0x800704C7);
    const string ClipboardPngMimeType = "image/png";
    const string ClipboardPngFileName = "clipboard.png";
    const string SupportedFilesLabel = "Supported Files";
    const string AllFilesLabel = "All Files";
    const string AllFilesPattern = "*.*";

    static readonly Guid FileOpenDialogClsid = typeof(FileOpenDialog).GUID;

    /// <summary>Shows a native <c>IFileOpenDialog</c> file picker and restores main window focus when it closes.</summary>
    /// <param name="title">Dialog window title.</param>
    /// <param name="allowMultiple">Whether multiple files may be selected.</param>
    /// <param name="extensions">Optional allowed file extensions (for example <c>.md</c> or <c>png</c>).</param>
    /// <returns>Selected absolute file paths, or an empty list when canceled.</returns>
    public static Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple, params string[] extensions) =>
        RunUiDialogAsync<IReadOnlyList<string>>(() => PickFilesOnUiThread(title, allowMultiple, extensions ?? []), []);

    /// <summary>Shows a native <c>IFileOpenDialog</c> folder picker and restores main window focus when it closes.</summary>
    /// <param name="title">Dialog window title.</param>
    /// <param name="initialDirectory">Optional starting folder path.</param>
    /// <returns>Selected folder path, or null when canceled.</returns>
    public static Task<string?> PickFolderAsync(string title, string? initialDirectory = null) =>
        RunUiDialogAsync<string?>(() => PickFolderOnUiThread(title, initialDirectory), null);

    /// <summary>Reads plain text from the system clipboard on the UI thread.</summary>
    /// <returns>Clipboard text, or null when no text format is available.</returns>
    public static Task<string?> ReadClipboardTextAsync()
    {
        DispatcherQueue? queue = FramelessWindowHost.MainDispatcherQueue;
        if (queue is null) return Task.FromResult<string?>(null);
        return AiStudioSessionWindow.RunOnDispatcherAsync<string?>(queue, static async () =>
        {
            global::Windows.ApplicationModel.DataTransfer.DataPackageView content = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            return content.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)
                ? await content.GetTextAsync().AsTask()
                : null;
        });
    }

    /// <summary>Writes plain text to the system clipboard and flushes it for persistence beyond app exit.</summary>
    /// <param name="text">Text content to copy.</param>
    /// <returns>Task completing once the clipboard package is published.</returns>
    public static Task WriteClipboardTextAsync(string text)
    {
        DispatcherQueue? queue = FramelessWindowHost.MainDispatcherQueue;
        if (queue is null) return Task.CompletedTask;
        return AiStudioSessionWindow.RunOnDispatcherAsync(queue, () =>
        {
            global::Windows.ApplicationModel.DataTransfer.DataPackage package = new();
            package.SetText(text ?? string.Empty);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            return Task.FromResult(true);
        });
    }

    /// <summary>Reads clipboard image content as PNG bytes using WinRT first, falling back to Win32 <c>PNG</c> and <c>CF_DIB</c>.</summary>
    /// <returns>PNG payload tuple, or null when the clipboard does not contain an image.</returns>
    public static Task<(byte[] Bytes, string MimeType, string SuggestedFileName)?> ReadClipboardImageAsync()
    {
        DispatcherQueue? queue = FramelessWindowHost.MainDispatcherQueue;
        return queue is null
            ? Task.FromResult<(byte[] Bytes, string MimeType, string SuggestedFileName)?>(null)
            : AiStudioSessionWindow.RunOnDispatcherAsync(queue, ReadClipboardImageOnUiThreadAsync);
    }

    /// <summary>Captures the primary display into an opaque PNG byte array via GDI <c>BitBlt</c> and <c>BitmapEncoder</c>.</summary>
    /// <returns>PNG bytes and pixel dimensions, or null when capture fails.</returns>
    public static async Task<(byte[] PngBytes, int Width, int Height)?> CaptureScreenAsync()
    {
        int width = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
        int height = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);
        if (width <= 0 || height <= 0) return null;

        try
        {
            byte[]? bgraPixels = CapturePrimaryScreenBgra(width, height);
            if (bgraPixels is null) return null;
            byte[] pngBytes = await EncodeBgraToPngAsync(bgraPixels, width, height);
            return pngBytes.Length > 0 ? (pngBytes, width, height) : null;
        }
        catch (Exception ex)
        {
            Log($"[NativeDesktopDialogs] CaptureScreenAsync failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }
    }

    /// <summary>Opens an external HTTP or HTTPS URL in the default browser while rejecting loopback, 0.0.0.x, and non-HTTP schemes.</summary>
    /// <param name="url">Candidate external URL.</param>
    public static void OpenExternalUrl(string url)
    {
        if (!IsAllowedExternalUrl(url, out Uri? validatedUri) || validatedUri is null)
        {
            Log($"[NativeDesktopDialogs] Blocked disallowed external URL: '{url}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        try { Process.Start(new ProcessStartInfo(validatedUri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Log($"[NativeDesktopDialogs] Failed to launch '{validatedUri.AbsoluteUri}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }
    }

    /// <summary>Checks whether a URL targets an external HTTP or HTTPS host (not localhost, loopback, 0.0.0.x, file, or javascript).</summary>
    /// <param name="url">Raw URL string.</param>
    /// <param name="validatedUri">Parsed URI when accepted.</param>
    /// <returns>True when safe to open externally; otherwise false.</returns>
    internal static bool IsAllowedExternalUrl(string? url, out Uri? validatedUri)
    {
        validatedUri = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

        string host = uri.DnsSafeHost.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(host) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return false;

        if (IPAddress.TryParse(host, out IPAddress? ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || (ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] == 0))
                return false;
        }

        validatedUri = uri;
        return true;
    }

    static async Task<(byte[] Bytes, string MimeType, string SuggestedFileName)?> ReadClipboardImageOnUiThreadAsync()
    {
        byte[]? pngBytes = await TryReadClipboardImageWinRtAsync() ?? await TryReadClipboardImageWin32Async();
        return pngBytes is { Length: > 0 } ? (pngBytes, ClipboardPngMimeType, ClipboardPngFileName) : null;
    }

    static Task<T> RunUiDialogAsync<T>(Func<T> dialogAction, T fallback)
    {
        DispatcherQueue? queue = FramelessWindowHost.MainDispatcherQueue;
        if (queue is null) return Task.FromResult(fallback);
        return AiStudioSessionWindow.RunOnDispatcherAsync(queue, () =>
        {
            try { return Task.FromResult(dialogAction()); }
            catch (COMException ex) when (ex.HResult == ErrorCancelledHResult) { return Task.FromResult(fallback); }
            catch (Exception ex)
            {
                Log($"[NativeDesktopDialogs] Native dialog failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
                return Task.FromResult(fallback);
            }
            finally { FramelessWindowHost.RestoreMainWindowFocus(); }
        });
    }

    static IReadOnlyList<string> PickFilesOnUiThread(string title, bool allowMultiple, string[] extensions)
    {
        Guid clsid = FileOpenDialogClsid;
        PInvoke.CoCreateInstance(in clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, out IFileOpenDialog dialog).ThrowOnFailure();

        dialog.GetOptions(out FILEOPENDIALOGOPTIONS options);
        options |= FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM | FILEOPENDIALOGOPTIONS.FOS_FILEMUSTEXIST | FILEOPENDIALOGOPTIONS.FOS_PATHMUSTEXIST | FILEOPENDIALOGOPTIONS.FOS_NOCHANGEDIR;
        if (allowMultiple) options |= FILEOPENDIALOGOPTIONS.FOS_ALLOWMULTISELECT;
        dialog.SetOptions(options);
        if (!string.IsNullOrWhiteSpace(title)) dialog.SetTitle(title);

        string pattern = BuildExtensionFilterPattern(extensions);
        if (!string.IsNullOrEmpty(pattern)) ApplyFileFilters(dialog, pattern);

        dialog.Show(FramelessWindowHost.MainWindowHandle);
        if (!allowMultiple)
        {
            dialog.GetResult(out IShellItem singleItem);
            string? singlePath = ReadShellItemPath(singleItem);
            return string.IsNullOrEmpty(singlePath) ? (string[])[] : (string[])[singlePath];
        }

        dialog.GetResults(out IShellItemArray items);
        items.GetCount(out uint count);
        List<string> selectedPaths = [];
        for (uint index = 0; index < count; index++)
        {
            items.GetItemAt(index, out IShellItem item);
            string? path = ReadShellItemPath(item);
            if (!string.IsNullOrEmpty(path)) selectedPaths.Add(path);
        }
        return selectedPaths;
    }

    static string? PickFolderOnUiThread(string title, string? initialDirectory)
    {
        Guid clsid = FileOpenDialogClsid;
        PInvoke.CoCreateInstance(in clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, out IFileOpenDialog dialog).ThrowOnFailure();

        dialog.GetOptions(out FILEOPENDIALOGOPTIONS options);
        options |= FILEOPENDIALOGOPTIONS.FOS_PICKFOLDERS | FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM | FILEOPENDIALOGOPTIONS.FOS_PATHMUSTEXIST | FILEOPENDIALOGOPTIONS.FOS_NOCHANGEDIR;
        dialog.SetOptions(options);
        if (!string.IsNullOrWhiteSpace(title)) dialog.SetTitle(title);

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            if (PInvoke.SHCreateItemFromParsingName(initialDirectory, null, out IShellItem folderItem).Succeeded) dialog.SetFolder(folderItem);
        }

        dialog.Show(FramelessWindowHost.MainWindowHandle);
        dialog.GetResult(out IShellItem selectedItem);
        return ReadShellItemPath(selectedItem);
    }

    static unsafe string? ReadShellItemPath(IShellItem item)
    {
        item.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out PWSTR pathPointer);
        try { return pathPointer.Value is null ? null : Marshal.PtrToStringUni((nint)pathPointer.Value); }
        finally { if (pathPointer.Value is not null) PInvoke.CoTaskMemFree(pathPointer.Value); }
    }

    static string BuildExtensionFilterPattern(string[] extensions)
    {
        List<string> patterns = [];
        foreach (string raw in extensions)
        {
            string trimmed = raw.Trim().TrimStart('*');
            if (string.IsNullOrEmpty(trimmed)) continue;
            patterns.Add(trimmed.StartsWith('.') ? "*" + trimmed : "*." + trimmed);
        }
        return string.Join(';', patterns);
    }

    static unsafe void ApplyFileFilters(IFileOpenDialog dialog, string pattern)
    {
        fixed (char* matchingLabelPtr = SupportedFilesLabel)
        fixed (char* patternPtr = pattern)
        fixed (char* allLabelPtr = AllFilesLabel)
        fixed (char* allPatternPtr = AllFilesPattern)
        {
            COMDLG_FILTERSPEC[] specs =
            [
                new COMDLG_FILTERSPEC { pszName = matchingLabelPtr, pszSpec = patternPtr },
                new COMDLG_FILTERSPEC { pszName = allLabelPtr, pszSpec = allPatternPtr }
            ];
            dialog.SetFileTypes(specs);
        }
    }

    static async Task<byte[]?> TryReadClipboardImageWinRtAsync()
    {
        try
        {
            global::Windows.ApplicationModel.DataTransfer.DataPackageView content = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!content.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap)) return null;
            RandomAccessStreamReference bitmapRef = await content.GetBitmapAsync().AsTask();
            using IRandomAccessStreamWithContentType stream = await bitmapRef.OpenReadAsync().AsTask();
            return await TranscodeStreamToPngAsync(stream);
        }
        catch (Exception ex)
        {
            Log($"[NativeDesktopDialogs] WinRT clipboard image read failed, falling back to Win32: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }
    }

    static async Task<byte[]?> TryReadClipboardImageWin32Async()
    {
        byte[]? rawPng = null;
        byte[]? bmpFile = null;
        if (!PInvoke.OpenClipboard(HWND.Null)) return null;
        try
        {
            uint pngFormat = PInvoke.RegisterClipboardFormat("PNG");
            if (pngFormat != 0 && PInvoke.IsClipboardFormatAvailable(pngFormat))
            {
                rawPng = CopyClipboardGlobalBytes(pngFormat);
            }
            else if (PInvoke.IsClipboardFormatAvailable(CfDib))
            {
                byte[]? dibBytes = CopyClipboardGlobalBytes(CfDib);
                if (dibBytes is { Length: >= 40 }) bmpFile = WrapDibAsBmpFile(dibBytes);
            }
        }
        finally { PInvoke.CloseClipboard(); }

        if (rawPng is { Length: > 0 }) return rawPng;
        if (bmpFile is not { Length: > 0 }) return null;

        using InMemoryRandomAccessStream stream = new();
        await stream.WriteAsync(bmpFile.AsBuffer()).AsTask();
        stream.Seek(0);
        return await TranscodeStreamToPngAsync(stream);
    }

    static unsafe byte[]? CopyClipboardGlobalBytes(uint format)
    {
        HANDLE handle = PInvoke.GetClipboardData(format);
        if (handle.IsNull) return null;

        HGLOBAL globalHandle = new(handle.Value);
        nuint size = PInvoke.GlobalSize(globalHandle);
        if (size == 0 || size > int.MaxValue) return null;

        void* lockedPtr = PInvoke.GlobalLock(globalHandle);
        if (lockedPtr is null) return null;
        try
        {
            byte[] buffer = new byte[(int)size];
            Marshal.Copy((nint)lockedPtr, buffer, 0, buffer.Length);
            return buffer;
        }
        finally { PInvoke.GlobalUnlock(globalHandle); }
    }

    static byte[] WrapDibAsBmpFile(byte[] dibBytes)
    {
        uint headerSize = BitConverter.ToUInt32(dibBytes, 0);
        ushort bitCount = BitConverter.ToUInt16(dibBytes, 14);
        uint compression = BitConverter.ToUInt32(dibBytes, 16);
        uint colorsUsed = BitConverter.ToUInt32(dibBytes, 32);
        uint paletteColors = colorsUsed > 0 ? colorsUsed : (bitCount <= 8 ? 1u << bitCount : 0u);
        uint maskBytes = headerSize == 40 && compression == BiBitfields ? 12u : 0u;
        uint pixelOffset = (uint)BitmapFileHeaderBytes + headerSize + maskBytes + (paletteColors * 4u);

        byte[] bmp = new byte[BitmapFileHeaderBytes + dibBytes.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2, 4), (uint)bmp.Length);
        BitConverter.TryWriteBytes(bmp.AsSpan(10, 4), pixelOffset);
        dibBytes.CopyTo(bmp.AsSpan(BitmapFileHeaderBytes));
        return bmp;
    }

    static unsafe byte[]? CapturePrimaryScreenBgra(int width, int height)
    {
        HDC screenDc = PInvoke.GetDC(HWND.Null);
        if (screenDc.IsNull) return null;

        HDC memoryDc = HDC.Null;
        HBITMAP bitmap = HBITMAP.Null;
        HGDIOBJ previousObject = HGDIOBJ.Null;
        try
        {
            memoryDc = PInvoke.CreateCompatibleDC(screenDc);
            bitmap = PInvoke.CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc.IsNull || bitmap.IsNull) return null;

            previousObject = PInvoke.SelectObject(memoryDc, new HGDIOBJ(bitmap.Value));
            ROP_CODE copyFlags = (ROP_CODE)((uint)ROP_CODE.SRCCOPY | (uint)ROP_CODE.CAPTUREBLT);
            if (!PInvoke.BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, copyFlags)) return null;

            PInvoke.SelectObject(memoryDc, previousObject);
            previousObject = HGDIOBJ.Null;

            BITMAPINFO info = new()
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = width, biHeight = -height,
                    biPlanes = 1, biBitCount = 32, biCompression = (uint)BI_COMPRESSION.BI_RGB
                }
            };
            byte[] pixels = new byte[width * height * 4];
            fixed (byte* pixelPtr = pixels)
            {
                if (PInvoke.GetDIBits(memoryDc, bitmap, 0, (uint)height, pixelPtr, &info, DIB_USAGE.DIB_RGB_COLORS) == 0) return null;
            }
            for (int index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
            return pixels;
        }
        finally
        {
            if (!previousObject.IsNull && !memoryDc.IsNull) PInvoke.SelectObject(memoryDc, previousObject);
            if (!bitmap.IsNull) PInvoke.DeleteObject(new HGDIOBJ(bitmap.Value));
            if (!memoryDc.IsNull) PInvoke.DeleteDC(memoryDc);
            PInvoke.ReleaseDC(HWND.Null, screenDc);
        }
    }

    static async Task<byte[]> TranscodeStreamToPngAsync(IRandomAccessStream sourceStream)
    {
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(sourceStream).AsTask();
        PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask();
        return await EncodeBgraToPngAsync(pixelData.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    static async Task<byte[]> EncodeBgraToPngAsync(byte[] bgraPixels, int width, int height)
    {
        using InMemoryRandomAccessStream output = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask();
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, bgraPixels);
        await encoder.FlushAsync().AsTask();
        output.Seek(0);
        using DataReader reader = new(output.GetInputStreamAt(0));
        uint length = (uint)output.Size;
        await reader.LoadAsync(length).AsTask();
        byte[] bytes = new byte[length];
        reader.ReadBytes(bytes);
        return bytes;
    }
}
#endif
