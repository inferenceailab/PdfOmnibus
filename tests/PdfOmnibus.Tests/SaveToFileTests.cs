namespace PdfOmnibus.Tests;

/// <summary>Saving to a path either writes a complete file or leaves the disk as it was.</summary>
public sealed class SaveToFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("pdfomnibus-tests-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string PathFor(string fileName) => Path.Combine(_directory.FullName, fileName);

    private static PdfDocument ValidDocument(string title = "Valid")
    {
        var document = new PdfDocument();
        document.Info.Title = title;
        document.AddPage();
        return document;
    }

    // BeginText() without EndText() makes Save throw.
    private static PdfDocument BrokenDocument()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText();
        return document;
    }

    [Fact]
    public void Failed_save_leaves_no_file()
    {
        string path = PathFor("broken.pdf");

        Assert.Throws<InvalidOperationException>(() => BrokenDocument().Save(path));

        Assert.False(File.Exists(path));
        Assert.Empty(_directory.GetFiles());
    }

    [Fact]
    public void Failed_save_keeps_the_existing_file()
    {
        string path = PathFor("existing.pdf");
        ValidDocument().Save(path);
        PdfAssert.CheckFile(path);
        byte[] before = File.ReadAllBytes(path);

        Assert.Throws<InvalidOperationException>(() => BrokenDocument().Save(path));

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void Successful_save_writes_the_file_and_no_temporary_files()
    {
        string path = PathFor("ok.pdf");

        ValidDocument().Save(path);

        PdfAssert.CheckFile(path);
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void Save_replaces_an_existing_file()
    {
        string path = PathFor("replace.pdf");
        ValidDocument("First").Save(path);

        ValidDocument("Second").Save(path);

        string pdf = PdfAssert.CheckFile(path);
        Assert.Contains("(Second)", pdf);
        Assert.DoesNotContain("(First)", pdf);
    }
}
