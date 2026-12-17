# Prints fixture.html (from make_producer_fixtures.py source <folder>) to <folder>\word.pdf with Microsoft Word.
# SaveAs2 as PDF, not ExportAsFixedFormat: with Word hidden, ExportAsFixedFormat can wait forever on a dialog
# nobody sees (seen with Microsoft 365 Word 16.0).
param([Parameter(Mandatory)][string]$Folder)

$Folder = (Resolve-Path $Folder).Path
$word = New-Object -ComObject Word.Application
try {
    $word.Visible = $false
    $word.DisplayAlerts = 0
    # FileName, ConfirmConversions, ReadOnly, AddToRecentFiles
    $document = $word.Documents.Open((Join-Path $Folder 'fixture.html'), $false, $true, $false)
    try {
        # Word fills Author (and XMP dc:creator) with the Office user's name; don't put that in a fixture.
        $binding = [Reflection.BindingFlags]
        $author = [__ComObject].InvokeMember('Item', $binding::GetProperty, $null, $document.BuiltInDocumentProperties, @('Author'))
        [void][__ComObject].InvokeMember('Value', $binding::SetProperty, $null, $author, @('PdfLib'))
        $document.SaveAs2([ref](Join-Path $Folder 'word.pdf'), [ref]17) # 17: wdFormatPDF
    }
    finally {
        $document.Close(0) # 0: don't save
    }
}
finally {
    $word.Quit()
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($word)
}
"word.pdf: $((Get-Item (Join-Path $Folder 'word.pdf')).Length) bytes"
