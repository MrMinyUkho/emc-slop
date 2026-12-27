using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Emc.Host.Plugins;

/// Документ PDFium. Библиотека не потокобезопасна, поэтому все вызовы идут под одним замком.
sealed class PdfDocument : IDisposable
{
    const int ErrorPassword = 4;
    static readonly Lock Gate = new();
    static bool _ready;

    readonly FileStream _file;
    readonly GetBlock _read; // держит делегат живым, пока им пользуется нативный код
    readonly nint _formInfo;
    nint _document, _form;

    /// Размеры страниц в пунктах (1/72 дюйма).
    public IReadOnlyList<(double Width, double Height)> Pages { get; }

    PdfDocument(FileStream file, GetBlock read, nint document)
    {
        (_file, _read, _document) = (file, read, document);
        _formInfo = Marshal.AllocHGlobal(512);
        Marshal.Copy(new byte[512], 0, _formInfo, 512);
        Marshal.WriteInt32(_formInfo, 1); // FPDF_FORMFILLINFO.version
        _form = FPDFDOC_InitFormFillEnvironment(document, _formInfo);
        var pages = new (double, double)[FPDF_GetPageCount(document)];
        for (int i = 0; i < pages.Length; i++)
            pages[i] = FPDF_GetPageSizeByIndex(document, i, out double w, out double h) != 0 && w > 0 && h > 0 ? (w, h) : (595, 842);
        Pages = pages;
    }

    /// null — повреждён или не PDF.
    public static PdfDocument? Open(FileSample sample, string? password, out bool needsPassword)
    {
        needsPassword = false;
        var file = sample.Open();
        PdfDocument? result = null;
        try
        {
            GetBlock read = (_, position, buffer, size) =>
            {
                try
                {
                    var target = new byte[size];
                    if (RandomAccess.Read(file.SafeFileHandle, target, position) != (int)size) return 0;
                    Marshal.Copy(target, 0, buffer, (int)size);
                    return 1;
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { return 0; }
            };
            lock (Gate)
            {
                if (!_ready) { FPDF_InitLibrary(); _ready = true; }
                var access = new FileAccessCallbacks { Length = (uint)file.Length, Read = Marshal.GetFunctionPointerForDelegate(read) };
                nint document = FPDF_LoadCustomDocument(ref access, password);
                if (document == 0) needsPassword = FPDF_GetLastError() == ErrorPassword;
                else result = new PdfDocument(file, read, document);
                GC.KeepAlive(read);
            }
            return result;
        }
        finally { if (result == null) file.Dispose(); }
    }

    /// Рисует страницу в точный размер в пикселях; null — документ уже закрыт или страница битая.
    public BitmapSource? Render(int index, int width, int height)
    {
        int stride = width * 4;
        nint pixels = Marshal.AllocHGlobal((nint)stride * height);
        try
        {
            lock (Gate)
            {
                if (_document == 0) return null;
                nint page = FPDF_LoadPage(_document, index);
                if (page == 0) return null;
                nint bitmap = FPDFBitmap_CreateEx(width, height, 3, pixels, stride); // BGRx
                FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, 1); // с аннотациями
                if (_form != 0) FPDF_FFLDraw(_form, bitmap, page, 0, 0, width, height, 0, 1); // заполненные поля форм
                FPDFBitmap_Destroy(bitmap);
                FPDF_ClosePage(page);
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride * height, stride);
            image.Freeze();
            return image;
        }
        finally { Marshal.FreeHGlobal(pixels); }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_document == 0) return;
            if (_form != 0) FPDFDOC_ExitFormFillEnvironment(_form);
            FPDF_CloseDocument(_document);
            _document = _form = 0;
            Marshal.FreeHGlobal(_formInfo);
            _file.Dispose();
        }
        GC.KeepAlive(_read);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetBlock(nint param, uint position, nint buffer, uint size);
    [StructLayout(LayoutKind.Sequential)] struct FileAccessCallbacks { public uint Length; public nint Read, Param; }

    const string Dll = "pdfium";
    [DllImport(Dll)] static extern void FPDF_InitLibrary();
    [DllImport(Dll)] static extern nint FPDF_LoadCustomDocument(ref FileAccessCallbacks access, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Dll)] static extern uint FPDF_GetLastError();
    [DllImport(Dll)] static extern void FPDF_CloseDocument(nint document);
    [DllImport(Dll)] static extern int FPDF_GetPageCount(nint document);
    [DllImport(Dll)] static extern int FPDF_GetPageSizeByIndex(nint document, int index, out double width, out double height);
    [DllImport(Dll)] static extern nint FPDF_LoadPage(nint document, int index);
    [DllImport(Dll)] static extern void FPDF_ClosePage(nint page);
    [DllImport(Dll)] static extern nint FPDFBitmap_CreateEx(int width, int height, int format, nint scan0, int stride);
    [DllImport(Dll)] static extern int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Dll)] static extern void FPDFBitmap_Destroy(nint bitmap);
    [DllImport(Dll)] static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [DllImport(Dll)] static extern nint FPDFDOC_InitFormFillEnvironment(nint document, nint info);
    [DllImport(Dll)] static extern void FPDFDOC_ExitFormFillEnvironment(nint form);
    [DllImport(Dll)] static extern void FPDF_FFLDraw(nint form, nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
}
