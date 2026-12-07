// LitePDF: interactive form filling. Mouse and keyboard input is handed to PDFium's own form engine.
using System;
using System.Text;

namespace LitePDF
{
    public sealed partial class PdfDoc
    {
        int formFocusPage = -1;

        public bool HasForm { get { return form != IntPtr.Zero; } }
        public int FormFocusPage { get { return formFocusPage; } }

        /// <summary>Type of the form field under a page point, or -1 when there is none.</summary>
        public int FormFieldAt(int page, float x, float y)
        {
            if (form == IntPtr.Zero) return -1;
            return Native.FPDFPage_HasFormFieldAtPoint(form, Page(page), x, y);
        }

        /// <summary>kind: 0 move, 1 button down, 2 button up, 3 double click. mod uses PDFium flags (1 shift, 2 control). Returns true when a field took the event.</summary>
        public bool FormMouse(int page, int kind, float x, float y, int mod)
        {
            if (form == IntPtr.Zero) return false;
            IntPtr pg = Page(page);
            if (kind == 1)
            {
                if (formFocusPage < 0) PushUndo();   // one undo step per visit to the form
                pg = Page(page);
                formFocusPage = page;
                Dirty = true;
                Native.FORM_OnMouseMove(form, pg, mod, x, y);
                return Native.FORM_OnLButtonDown(form, pg, mod | 64, x, y) != 0;
            }
            if (kind == 2) return Native.FORM_OnLButtonUp(form, pg, mod, x, y) != 0;
            if (kind == 3) return Native.FORM_OnLButtonDoubleClick(form, pg, mod | 64, x, y) != 0;
            return Native.FORM_OnMouseMove(form, pg, mod, x, y) != 0;
        }

        public void FormKey(int key, int mod, bool down)
        {
            if (form == IntPtr.Zero || formFocusPage < 0) return;
            IntPtr pg = Page(formFocusPage);
            if (down) Native.FORM_OnKeyDown(form, pg, key, mod); else Native.FORM_OnKeyUp(form, pg, key, mod);
        }

        public void FormChar(char c, int mod)
        {
            if (form == IntPtr.Zero || formFocusPage < 0) return;
            Native.FORM_OnChar(form, Page(formFocusPage), c, mod);
        }

        public void FormSelectAll()
        {
            if (form != IntPtr.Zero && formFocusPage >= 0) Native.FORM_SelectAllText(form, Page(formFocusPage));
        }

        public string FormSelectedText()
        {
            if (form == IntPtr.Zero || formFocusPage < 0) return "";
            IntPtr pg = Page(formFocusPage);
            uint n = Native.FORM_GetSelectedText(form, pg, null, 0);
            if (n <= 2) return "";
            byte[] buf = new byte[n];
            Native.FORM_GetSelectedText(form, pg, buf, n);
            return Encoding.Unicode.GetString(buf, 0, (int)n - 2);
        }

        public void FormReplaceSelection(string text)
        {
            if (form != IntPtr.Zero && formFocusPage >= 0) Native.FORM_ReplaceSelection(form, Page(formFocusPage), text ?? "");
        }

        public void FormUndoTyping()
        {
            if (form != IntPtr.Zero && formFocusPage >= 0) Native.FORM_Undo(form, Page(formFocusPage));
        }

        /// <summary>Commits whatever is being typed into a field and releases the field.</summary>
        public void FormKillFocus()
        {
            if (form != IntPtr.Zero && formFocusPage >= 0) Native.FORM_ForceToKillFocus(form);
            formFocusPage = -1;
        }
    }
}
