// Renders XML through an XSLT stylesheet to PDF with PdfOmnibus.Fo, as tools/fo-compare/compare.py needs it:
//
//     dotnet run --project tools/fo-compare/FoRender -- <xml> <xsl> <output.pdf> [--base <folder>] [--fonts <folder>]
//
// It renders as the drop-in for Antenna House does (FoRenderer with FoRenderOptions.AntennaHouseService): PDF 1.4,
// colors as gray, installed fonts embedded, and with --fonts the fonts in that folder before them. Relative image
// paths resolve against --base (the current directory without it). Warnings go to standard error, one per line; a
// document that can't be formatted exits with code 2.
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;

if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: FoRender <xml> <xsl> <output.pdf> [--base <folder>] [--fonts <folder>]");
    return 1;
}

string? baseDirectory = args.SkipWhile(a => a != "--base").Skip(1).FirstOrDefault();
string? fontFolder = args.SkipWhile(a => a != "--fonts").Skip(1).FirstOrDefault();
FoRenderOptions service = FoRenderOptions.AntennaHouseService;
var options = service with
{
    Formatting = service.Formatting with { BaseDirectory = baseDirectory },
    Fonts = fontFolder is null ? service.Fonts : [new SystemFontResolver([fontFolder]), new SystemFontResolver()],
    Warning = Console.Error.WriteLine,
};
try
{
    File.WriteAllBytes(args[2], FoRenderer.Render(File.ReadAllBytes(args[0]), args[1], options));
    return 0;
}
catch (FoException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
