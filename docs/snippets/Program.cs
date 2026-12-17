// Runs every example of the guides in an empty folder (the first argument, or a new temporary one), so CI knows
// they work, not only that they compile.
using Snippets;

string folder = args.Length > 0 ? Path.GetFullPath(args[0]) : Directory.CreateTempSubdirectory("pdfomnibus-snippets").FullName;
Directory.CreateDirectory(folder);
Environment.CurrentDirectory = folder;
foreach (string asset in new[] { "*.ttf", "*.jpg", "*.png", "*.xml", "*.xsl", "*.html", "*.css" }.SelectMany(pattern => Directory.GetFiles(AppContext.BaseDirectory, pattern)))
{
    File.Copy(asset, Path.Combine(folder, Path.GetFileName(asset)), overwrite: true);
}

(string Name, Action Run)[] examples =
[
    ("first document", GettingStarted.FirstDocument),
    ("pages and units", GettingStarted.PagesAndUnits),
    ("drawing", GettingStarted.Drawing),
    ("fonts", GettingStarted.Fonts),
    ("a paragraph", GettingStarted.Paragraph),
    ("a layout", GettingStarted.Layout),
    ("opening a file", GettingStarted.Opening),
    ("text and fonts", TextAndFonts.Run),
    ("images", Images.Run),
    ("barcodes", BarcodesGuide.Run),
    ("layout", LayoutGuide.Run), // writes report.pdf, which the next ones read
    ("editing", Editing.Run),
    ("text extraction", Extraction.Run),
    ("annotations", AnnotationsGuide.Run),
    ("redaction", RedactionGuide.Run),
    ("forms, signatures, encryption", FormsAndSignatures.Run),
    ("PDF/A and PDF/UA", Standards.Run),
    ("XSL-FO", XslFoGuide.Run),
    ("HTML", HtmlGuide.Run),
];
foreach (var (name, run) in examples)
{
    run();
    Console.WriteLine($"ok  {name}");
}

Console.WriteLine($"{examples.Length} examples ran in {folder}");
