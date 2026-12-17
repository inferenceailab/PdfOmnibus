# PdfOmnibus.Shaping.HarfBuzz

Text shaping for [PdfOmnibus](https://github.com/inferenceailab/PdfOmnibus) with HarfBuzz: ligatures, kerning, marks placed on
letters, Arabic joining, Indic vowel signs and conjuncts. A separate package, so PdfOmnibus itself needs no native
libraries.

```csharp
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

using var harfBuzz = new HarfBuzzShaper();
var style = new TextStyle(arabicFont, 16) { Shaper = harfBuzz };
TextBlock block = TextBlock.Create("مرحبا بالعالم", style, width: 400);
page.Content.DrawText(block, x: 72, top: 720);
```

It brings HarfBuzz through HarfBuzzSharp, with the native libraries for Windows, macOS and Linux.
