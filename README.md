# LitePDF

A small, open source PDF reader and editor for Windows. One small program plus the PDFium engine (the same PDF engine Chrome uses). No installer, no account, no background services, no telemetry.

## Run it

Unzip the folder anywhere and start `LitePDF.exe`. Keep `pdfium.dll` next to it. It needs 64 bit Windows 10 or 11 and the .NET Framework 4.x that is already part of Windows.

To make it your PDF app: right click a PDF, choose Open with, Choose another app, and browse to `LitePDF.exe`.

## Reading

* Continuous scrolling, Fit Width, Fit Page, zoom from 10% to 800% (Ctrl+Wheel, Ctrl+Plus, Ctrl+Minus, Ctrl+0)
* Find with Enter, F3 and Shift+F3, optional match case
* Select text with the mouse, double click a word, Ctrl+A for the whole page, Ctrl+C to copy
* Password protected files, drag and drop, printing (Ctrl+P)

## Filling forms

With the Select tool, click any form field and type. Text boxes, multi line boxes, check boxes, radio buttons and drop downs all work. Tab moves to the next field, Esc leaves the field, Ctrl+C, Ctrl+X, Ctrl+V and Ctrl+A work inside a field. Save keeps the values in the file so any PDF reader sees them.

## Editing text

Pick **Edit Text** in the second toolbar. Every editable piece of the page gets a thin outline.

* Double click text (or select it and press Enter) to edit it
* With **Reflow** on (the default), you edit the whole paragraph. When you press Enter it rewraps, keeps justified text justified, and pushes or pulls the content below it in the same column. With Reflow off, you edit one line and nothing else moves
* Drag a line or an image to move it, or nudge it with the arrow keys (Shift for bigger steps)
* Del removes the selected text or image
* The size box and the Color button change the selected line
* **Add Text** places new text wherever you click, with the font, size, bold, italic and color from the toolbar
* **Rotate Page** and **Delete Page** act on the page you are looking at
* Ctrl+Z undoes, Ctrl+S saves, Ctrl+Shift+S saves a copy

### How edits keep the original look

Most PDFs only embed the letters they actually use. LitePDF first tries to keep the original font: if every letter you typed exists in that font anywhere nearby in the document, the text is rewritten in that font and looks exactly like its neighbors. If a letter is missing, only the affected words switch to the matching font installed on your PC (for example Calibri Bold for a Calibri Bold line), or to Arial, Times New Roman or Courier New when there is no match. The status bar tells you when that happens. Only the letters used get embedded, so files stay small.

## Scanned pages

Click **OCR** in the top toolbar. On a single page file it reads that page. On a longer file it asks whether to read the current page or every page that has no text of its own.

After that the scanned text can be found, selected and copied. In Edit Text it shows with dotted orange outlines, and double clicking a scanned line lets you retype it: LitePDF paints over the old line in the paper color and sets your new text on top in the ink color, using the font chosen in the toolbar (pick the one closest to the scan before you start). Del covers a scanned line.

LitePDF uses the text recognition built into Windows first, which needs nothing extra. If that is unavailable, it uses Tesseract when it is installed:

    winget install -e --id UB-Mannheim.TesseractOCR

## What is still out of reach

* Reflow works within one column on one page. Text does not flow onto the next page or into the next column; the status bar warns when content reaches the bottom of the page
* Text inside reusable blocks (some letterheads and stamps) can be seen and copied but not edited
* Scanned text is covered and retyped, not altered pixel by pixel, so the new line uses a regular font rather than the scan's own lettering

## Build from source

Double click `build.bat`. It uses the C# compiler that ships inside Windows, so no SDK or Visual Studio is needed. The source is in `src`.

`pdfium.dll` comes from the pdfium binaries project (https://github.com/bblanchon/pdfium-binaries), file `pdfium-win-x64.tgz`, build 160.0.8165.0.

## License

LitePDF is MIT licensed, see `LICENSE.txt`. PDFium and its components keep their own licenses, see the `licenses` folder.
