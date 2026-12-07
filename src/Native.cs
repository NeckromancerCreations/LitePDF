// LitePDF: PDFium P/Invoke bindings (64 bit only).
using System;
using System.Runtime.InteropServices;

namespace LitePDF
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct FS_MATRIX { public float a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FS_SIZEF { public float width, height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FPDF_FILEWRITE { public int version; public IntPtr WriteBlock; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int WriteBlockDelegate(IntPtr self, IntPtr data, uint size);

    internal static class Native
    {
        const string L = "pdfium";

        public const int OBJ_TEXT = 1, OBJ_PATH = 2, OBJ_IMAGE = 3, OBJ_FORM = 5;
        public const int FPDF_ANNOT = 0x01;
        public const int FPDF_PRINTING = 0x800;
        public const int BITMAP_BGRA = 4;
        public const int FONT_TRUETYPE = 2;
        public const uint SAVE_NO_INCREMENTAL = 2;
        public const uint SAVE_SUBSET_NEW_FONTS = 8;
        public const uint ERR_PASSWORD = 4;

        [DllImport(L)] public static extern void FPDF_InitLibrary();
        [DllImport(L)] public static extern uint FPDF_GetLastError();
        [DllImport(L)] public static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, UIntPtr size, [MarshalAs(UnmanagedType.LPStr)] string password);
        [DllImport(L)] public static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(L)] public static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(L)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out FS_SIZEF size);
        [DllImport(L)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(L)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(L)] public static extern int FPDFPage_GetRotation(IntPtr page);
        [DllImport(L)] public static extern void FPDFPage_SetRotation(IntPtr page, int rotate);
        [DllImport(L)] public static extern void FPDFPage_Delete(IntPtr doc, int index);
        [DllImport(L)] public static extern int FPDF_DeviceToPage(IntPtr page, int sx, int sy, int w, int h, int rot, int dx, int dy, out double px, out double py);
        [DllImport(L)] public static extern int FPDF_PageToDevice(IntPtr page, int sx, int sy, int w, int h, int rot, double px, double py, out int dx, out int dy);

        [DllImport(L)] public static extern IntPtr FPDFBitmap_CreateEx(int w, int h, int format, IntPtr scan0, int stride);
        [DllImport(L)] public static extern int FPDFBitmap_FillRect(IntPtr bmp, int l, int t, int w, int h, uint color);
        [DllImport(L)] public static extern void FPDFBitmap_Destroy(IntPtr bmp);
        [DllImport(L)] public static extern void FPDF_RenderPageBitmap(IntPtr bmp, IntPtr page, int sx, int sy, int w, int h, int rot, int flags);

        // Forms (drawing of filled fields only)
        [DllImport(L)] public static extern int FPDF_GetFormType(IntPtr doc);
        [DllImport(L)] public static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr doc, IntPtr info);
        [DllImport(L)] public static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
        [DllImport(L)] public static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr form);
        [DllImport(L)] public static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr form);
        [DllImport(L)] public static extern void FPDF_FFLDraw(IntPtr form, IntPtr bmp, IntPtr page, int sx, int sy, int w, int h, int rot, int flags);

        // Text
        [DllImport(L)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(L)] public static extern void FPDFText_ClosePage(IntPtr tp);
        [DllImport(L)] public static extern int FPDFText_CountChars(IntPtr tp);
        [DllImport(L)] public static extern uint FPDFText_GetUnicode(IntPtr tp, int index);
        [DllImport(L)] public static extern int FPDFText_IsGenerated(IntPtr tp, int index);
        [DllImport(L)] public static extern IntPtr FPDFText_GetTextObject(IntPtr tp, int index);
        [DllImport(L)] public static extern int FPDFText_GetText(IntPtr tp, int start, int count, [Out] byte[] buffer);
        [DllImport(L)] public static extern int FPDFText_CountRects(IntPtr tp, int start, int count);
        [DllImport(L)] public static extern int FPDFText_GetRect(IntPtr tp, int index, out double l, out double t, out double r, out double b);
        [DllImport(L)] public static extern int FPDFText_GetCharIndexAtPos(IntPtr tp, double x, double y, double xTol, double yTol);
        [DllImport(L)] public static extern IntPtr FPDFText_FindStart(IntPtr tp, [MarshalAs(UnmanagedType.LPWStr)] string what, uint flags, int start);
        [DllImport(L)] public static extern int FPDFText_FindNext(IntPtr h);
        [DllImport(L)] public static extern int FPDFText_FindPrev(IntPtr h);
        [DllImport(L)] public static extern int FPDFText_GetSchResultIndex(IntPtr h);
        [DllImport(L)] public static extern int FPDFText_GetSchCount(IntPtr h);
        [DllImport(L)] public static extern void FPDFText_FindClose(IntPtr h);

        // Editing
        [DllImport(L)] public static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(L)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(L)] public static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(L)] public static extern int FPDFPageObj_GetBounds(IntPtr obj, out float l, out float b, out float r, out float t);
        [DllImport(L)] public static extern int FPDFPageObj_GetMatrix(IntPtr obj, out FS_MATRIX m);
        [DllImport(L)] public static extern int FPDFPageObj_SetMatrix(IntPtr obj, ref FS_MATRIX m);
        [DllImport(L)] public static extern void FPDFPageObj_Transform(IntPtr obj, double a, double b, double c, double d, double e, double f);
        [DllImport(L)] public static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(L)] public static extern int FPDFPageObj_SetFillColor(IntPtr obj, uint r, uint g, uint b, uint a);
        [DllImport(L)] public static extern void FPDFPageObj_Destroy(IntPtr obj);
        [DllImport(L)] public static extern void FPDFPage_InsertObject(IntPtr page, IntPtr obj);
        [DllImport(L)] public static extern int FPDFPage_InsertObjectAtIndex(IntPtr page, IntPtr obj, UIntPtr index);
        [DllImport(L)] public static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr obj);
        [DllImport(L)] public static extern int FPDFPage_GenerateContent(IntPtr page);
        [DllImport(L)] public static extern uint FPDFTextObj_GetText(IntPtr obj, IntPtr tp, [Out] byte[] buffer, uint length);
        [DllImport(L)] public static extern int FPDFText_SetText(IntPtr obj, [MarshalAs(UnmanagedType.LPWStr)] string text);
        [DllImport(L)] public static extern int FPDFTextObj_GetFontSize(IntPtr obj, out float size);
        [DllImport(L)] public static extern IntPtr FPDFTextObj_GetFont(IntPtr obj);
        [DllImport(L)] public static extern int FPDFTextObj_GetTextRenderMode(IntPtr obj);
        [DllImport(L)] public static extern UIntPtr FPDFFont_GetBaseFontName(IntPtr font, [Out] byte[] buffer, UIntPtr length);
        [DllImport(L)] public static extern int FPDFFont_GetIsEmbedded(IntPtr font);
        [DllImport(L)] public static extern IntPtr FPDFText_LoadFont(IntPtr doc, byte[] data, uint size, int fontType, int cid);
        [DllImport(L)] public static extern IntPtr FPDFPageObj_CreateTextObj(IntPtr doc, IntPtr font, float size);
        [DllImport(L)] public static extern IntPtr FPDFPageObj_NewTextObj(IntPtr doc, [MarshalAs(UnmanagedType.LPStr)] string font, float size);

        // Interactive forms
        [DllImport(L)] public static extern int FPDFPage_HasFormFieldAtPoint(IntPtr form, IntPtr page, double x, double y);
        [DllImport(L)] public static extern int FORM_OnMouseMove(IntPtr form, IntPtr page, int mod, double x, double y);
        [DllImport(L)] public static extern int FORM_OnLButtonDown(IntPtr form, IntPtr page, int mod, double x, double y);
        [DllImport(L)] public static extern int FORM_OnLButtonUp(IntPtr form, IntPtr page, int mod, double x, double y);
        [DllImport(L)] public static extern int FORM_OnLButtonDoubleClick(IntPtr form, IntPtr page, int mod, double x, double y);
        [DllImport(L)] public static extern int FORM_OnKeyDown(IntPtr form, IntPtr page, int key, int mod);
        [DllImport(L)] public static extern int FORM_OnKeyUp(IntPtr form, IntPtr page, int key, int mod);
        [DllImport(L)] public static extern int FORM_OnChar(IntPtr form, IntPtr page, int ch, int mod);
        [DllImport(L)] public static extern int FORM_ForceToKillFocus(IntPtr form);
        [DllImport(L)] public static extern int FORM_SelectAllText(IntPtr form, IntPtr page);
        [DllImport(L)] public static extern void FORM_ReplaceSelection(IntPtr form, IntPtr page, [MarshalAs(UnmanagedType.LPWStr)] string text);
        [DllImport(L)] public static extern uint FORM_GetSelectedText(IntPtr form, IntPtr page, [Out] byte[] buffer, uint length);
        [DllImport(L)] public static extern int FORM_Undo(IntPtr form, IntPtr page);

        // Shapes and text render mode (used for scanned page editing)
        [DllImport(L)] public static extern int FPDFTextObj_SetTextRenderMode(IntPtr obj, int mode);
        [DllImport(L)] public static extern IntPtr FPDFPageObj_CreateNewRect(float x, float y, float w, float h);
        [DllImport(L)] public static extern int FPDFPath_SetDrawMode(IntPtr path, int fillMode, int stroke);

        [DllImport(L)] public static extern int FPDF_SaveAsCopy(IntPtr doc, ref FPDF_FILEWRITE fw, uint flags);
    }
}
