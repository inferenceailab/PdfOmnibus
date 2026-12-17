// Renders an HTML file to PDF with PdfOmnibus.Html, as tools/html-compare/compare.py needs it:
//
//     dotnet run --project tools/html-compare/HtmlRender -- <input.html> <output.pdf> [--fonts <folder>]
//
// Relative URLs resolve against the file's folder. With --fonts, the fonts in that folder come before the installed
// ones. Warnings go to standard error, one per line; a document PdfOmnibus can't lay out exits with code 2.
using PdfOmnibus.Fonts;
using PdfOmnibus.Html;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: HtmlRender <input.html> <output.pdf> [--fonts <folder>]");
    return 1;
}

string? fontFolder = args.SkipWhile(a => a != "--fonts").Skip(1).FirstOrDefault();
var options = new HtmlRenderOptions
{
    Fonts = fontFolder is null ? null : [new SystemFontResolver([fontFolder]), new SystemFontResolver()],
    Warning = Console.Error.WriteLine,
};
try
{
    File.WriteAllBytes(args[1], HtmlRenderer.RenderFile(args[0], options));
    return 0;
}
catch (HtmlException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
