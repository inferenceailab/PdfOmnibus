using PdfOmnibus;
using PdfOmnibus.Reading;

namespace Snippets;

/// <summary>The examples of docs/site/guide/text-extraction.md.</summary>
internal static class Extraction
{
    public static void Run()
    {
        #region text
        PdfDocument document = PdfDocument.Open("report.pdf");
        foreach (PdfPage page in document.Pages)
        {
            Console.WriteLine(page.ExtractText()); // in reading order: columns one after the other
        }
        #endregion

        #region letters
        // Each letter with where it is, its size and font: to find text on the page, or redo the layout.
        IReadOnlyList<Letter> letters = document.Pages[0].GetLetters();
        foreach (Letter letter in letters.Take(5))
        {
            Console.WriteLine($"'{letter.Text}' at ({letter.X:0.0}, {letter.Y:0.0}), {letter.FontSize:0.#} pt {letter.FontName}");
        }
        #endregion
    }
}
