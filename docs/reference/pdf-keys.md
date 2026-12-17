# PDF keys in PdfOmnibus

Which keys each dictionary PdfOmnibus wraps has (ISO 32000-1), and how PdfOmnibus handles them: by the members named,
by itself ("written by PdfOmnibus"), or not yet ("—": use the wrapper's `Dictionary`). Generated from
`src/PdfOmnibus/Reference/PdfKeyReference.cs` by `PdfKeyReferenceTests`; don't edit by hand.

## Document catalog: `PdfDocument`

ISO 32000-1, 7.7.2, Table 28. PdfOmnibus handles 10 of 29 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/Type` | name | yes | 1.0 | written by PdfOmnibus | Catalog |
| `/Version` | name |  | 1.4 | — | A PDF version above the file header's |
| `/Extensions` | dictionary |  | 1.7 | — | Developer extensions to ISO 32000 |
| `/Pages` | dictionary | yes | 1.0 | `AddPage`, `Pages` | The root of the page tree |
| `/PageLabels` | number tree |  | 1.3 | `SetPageLabel`, `GetPageLabel` | Page numbers a viewer shows |
| `/Names` | dictionary |  | 1.2 | `SetNamedDestination` | Name trees: destinations, attachments and more |
| `/Dests` | dictionary |  | 1.1 | — | Named destinations, the PDF 1.1 way |
| `/ViewerPreferences` | dictionary |  | 1.2 | `ViewerPreferences` | How the viewer's window looks |
| `/PageLayout` | name |  | 1.0 | `PageLayout` | How pages are laid out when the document opens |
| `/PageMode` | name |  | 1.0 | `PageMode` | Bookmarks, thumbnails or full screen when it opens |
| `/Outlines` | dictionary |  | 1.0 | `Outline` | The bookmarks |
| `/Threads` | array |  | 1.1 | — | Article threads |
| `/OpenAction` | array or dictionary |  | 1.1 | `OpenAction` | Where the document opens |
| `/AA` | dictionary |  | 1.4 | — | Actions on document events |
| `/URI` | dictionary |  | 1.1 | — | The base address for relative URIs |
| `/AcroForm` | dictionary |  | 1.2 | — | Interactive form fields |
| `/Metadata` | stream |  | 1.4 | `IncludeXmpMetadata` | XMP metadata, written from Info at every save |
| `/StructTreeRoot` | dictionary |  | 1.3 | — | The structure tree of a tagged PDF |
| `/MarkInfo` | dictionary |  | 1.4 | — | Whether the document is tagged |
| `/Lang` | text string |  | 1.4 | — | The document's natural language |
| `/SpiderInfo` | dictionary |  | 1.3 | — | Web Capture information |
| `/OutputIntents` | array |  | 1.4 | — | Output color conditions, needed for PDF/A |
| `/PieceInfo` | dictionary |  | 1.4 | — | Private data of the application that wrote it |
| `/OCProperties` | dictionary |  | 1.5 | — | Optional content (layers) |
| `/Perms` | dictionary |  | 1.5 | — | Permission handlers |
| `/Legal` | dictionary |  | 1.5 | — | Content that may affect a signature's legal meaning |
| `/Requirements` | array |  | 1.7 | — | Features a viewer needs to show the document |
| `/Collection` | dictionary |  | 1.7 | — | Presents the document as a portfolio |
| `/NeedsRendering` | boolean |  | 1.7 | — | Whether an XFA form must be rendered |

## Page: `PdfPage`

ISO 32000-1, 7.7.3.3, Table 30. PdfOmnibus handles 7 of 30 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/Type` | name | yes | 1.0 | written by PdfOmnibus | Page |
| `/Parent` | dictionary | yes | 1.0 | written by PdfOmnibus | The page tree node above it |
| `/LastModified` | date |  | 1.3 | — | When the page last changed |
| `/Resources` | dictionary | yes | 1.0 | `Content` | Fonts, images and graphics states the content uses; inheritable |
| `/MediaBox` | rectangle | yes | 1.0 | `Width`, `Height` | The page's size; inheritable |
| `/CropBox` | rectangle |  | 1.0 | — | The visible region; inheritable |
| `/BleedBox` | rectangle |  | 1.3 | — | The region to clip to in production |
| `/TrimBox` | rectangle |  | 1.3 | — | The finished page's size after trimming |
| `/ArtBox` | rectangle |  | 1.3 | — | The meaningful content's extent |
| `/BoxColorInfo` | dictionary |  | 1.4 | — | Colors for showing the boxes |
| `/Contents` | stream or array |  | 1.0 | `Content` | The content stream |
| `/Rotate` | integer |  | 1.0 | `Rotation` | Clockwise rotation in multiples of 90; inheritable |
| `/Group` | dictionary |  | 1.4 | — | The page's transparency group |
| `/Thumb` | stream |  | 1.0 | — | A thumbnail image |
| `/B` | array |  | 1.1 | — | Article beads |
| `/Dur` | number |  | 1.1 | — | Seconds the page shows in a presentation |
| `/Trans` | dictionary |  | 1.1 | — | The transition effect in a presentation |
| `/Annots` | array |  | 1.0 | `AddLink` | The annotations, such as links |
| `/AA` | dictionary |  | 1.2 | — | Actions when the page opens or closes |
| `/Metadata` | stream |  | 1.4 | — | The page's XMP metadata |
| `/PieceInfo` | dictionary |  | 1.3 | — | Private data of the application that wrote it |
| `/StructParents` | integer |  | 1.3 | — | The page's key in the structure tree's parent tree |
| `/ID` | byte string |  | 1.3 | — | Web Capture identifier |
| `/PZ` | number |  | 1.3 | — | Preferred zoom for Web Capture |
| `/SeparationInfo` | dictionary |  | 1.3 | — | Color separation information |
| `/Tabs` | name |  | 1.5 | — | The tab order of the annotations |
| `/TemplateInstantiated` | name |  | 1.5 | — | The template the page was made from |
| `/PresSteps` | dictionary |  | 1.5 | — | Presentation steps |
| `/UserUnit` | number |  | 1.6 | — | The size of a user space unit, in 1/72 inch |
| `/VP` | array |  | 1.6 | — | Viewports and their measurement units |

## Document information: `DocumentInfo`

ISO 32000-1, 14.3.3, Table 317. PdfOmnibus handles 8 of 9 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/Title` | text string |  | 1.1 | `Title` | The document's title |
| `/Author` | text string |  | 1.0 | `Author` | Who wrote it |
| `/Subject` | text string |  | 1.1 | `Subject` | What it is about |
| `/Keywords` | text string |  | 1.1 | `Keywords` | Keywords |
| `/Creator` | text string |  | 1.0 | `Creator` | The application that made the original content |
| `/Producer` | text string |  | 1.0 | `Producer` | The application that wrote the PDF |
| `/CreationDate` | date |  | 1.0 | `CreationDate` | When it was created |
| `/ModDate` | date |  | 1.1 | `ModificationDate` | When it last changed |
| `/Trapped` | name |  | 1.3 | — | Whether it has been trapped for printing |

## Outline: `Outline`

ISO 32000-1, 12.3.3, Table 152. PdfOmnibus handles 4 of 4 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/Type` | name |  | 1.0 | written by PdfOmnibus | Outlines |
| `/First` | dictionary |  | 1.0 | `Add`, `Items` | The first top-level bookmark |
| `/Last` | dictionary |  | 1.0 | written by PdfOmnibus | The last top-level bookmark |
| `/Count` | integer |  | 1.0 | written by PdfOmnibus | How many bookmarks are visible |

## Outline item (bookmark): `OutlineItem`

ISO 32000-1, 12.3.3, Table 153. PdfOmnibus handles 11 of 12 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/Title` | text string | yes | 1.0 | `Title` | The text shown |
| `/Parent` | dictionary | yes | 1.0 | written by PdfOmnibus | The item above it |
| `/Prev` | dictionary |  | 1.0 | written by PdfOmnibus | The item before it |
| `/Next` | dictionary |  | 1.0 | written by PdfOmnibus | The item after it |
| `/First` | dictionary |  | 1.0 | `Add`, `Children` | Its first child |
| `/Last` | dictionary |  | 1.0 | written by PdfOmnibus | Its last child |
| `/Count` | integer |  | 1.0 | `IsOpen` | Items visible below it; negative when closed |
| `/Dest` | name, string or array |  | 1.0 | `Add` | Where it goes |
| `/A` | dictionary |  | 1.1 | `Add`, `FileDestination` | An action instead of a destination, such as opening another file |
| `/SE` | dictionary |  | 1.3 | — | The structure element it refers to |
| `/C` | array |  | 1.4 | `Color` | The title's RGB color |
| `/F` | integer |  | 1.4 | `IsBold`, `IsItalic` | Bold and italic flags |

## Link annotation: `LinkAnnotation`

ISO 32000-1, 12.5.2, Table 164; 12.5.6.5, Table 173. PdfOmnibus handles 6 of 19 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/Type` | name |  | 1.0 | written by PdfOmnibus | Annot |
| `/Subtype` | name | yes | 1.0 | written by PdfOmnibus | Link |
| `/Rect` | rectangle | yes | 1.0 | written by PdfOmnibus | Where the link is on the page |
| `/Contents` | text string |  | 1.0 | — | Alternate text |
| `/P` | dictionary |  | 1.3 | — | The page it is on |
| `/NM` | text string |  | 1.4 | — | A name unique on the page |
| `/M` | date or string |  | 1.1 | — | When it last changed |
| `/F` | integer |  | 1.1 | — | Flags: hidden, print, no zoom and more |
| `/AP` | dictionary |  | 1.2 | — | Appearance streams |
| `/Border` | array |  | 1.0 | written by PdfOmnibus | The border; PdfOmnibus draws none |
| `/C` | array |  | 1.1 | — | The border's color |
| `/StructParent` | integer |  | 1.3 | — | Its key in the structure tree's parent tree |
| `/OC` | dictionary |  | 1.5 | — | Optional content it belongs to |
| `/A` | dictionary |  | 1.1 | `Uri`, `FileDestination`, `NewWindow` | The action, such as opening a web address or another file |
| `/Dest` | name, string or array |  | 1.0 | `Destination` | Where it goes |
| `/H` | name |  | 1.2 | — | How it highlights when clicked |
| `/PA` | dictionary |  | 1.3 | — | The URI action it came from |
| `/QuadPoints` | array |  | 1.6 | — | Quadrilaterals that make up the link |
| `/BS` | dictionary |  | 1.6 | — | Border style |

## Viewer preferences: `ViewerPreferences`

ISO 32000-1, 12.2, Table 150. PdfOmnibus handles 7 of 17 keys.

| Key | Type | Required | Since | PdfOmnibus | What it is for |
|---|---|---|---|---|---|
| `/HideToolbar` | boolean |  | 1.0 | `HideToolbar` | Hide the toolbars |
| `/HideMenubar` | boolean |  | 1.0 | `HideMenubar` | Hide the menu bar |
| `/HideWindowUI` | boolean |  | 1.0 | `HideWindowUI` | Hide scroll bars and navigation controls |
| `/FitWindow` | boolean |  | 1.0 | `FitWindow` | Size the window to the first page |
| `/CenterWindow` | boolean |  | 1.0 | `CenterWindow` | Center the window on the screen |
| `/DisplayDocTitle` | boolean |  | 1.4 | `DisplayDocTitle` | Show the title, not the file name |
| `/NonFullScreenPageMode` | name |  | 1.0 | — | The page mode after leaving full screen |
| `/Direction` | name |  | 1.3 | `Direction` | The pages' reading order |
| `/ViewArea` | name |  | 1.4 | — | The page box shown |
| `/ViewClip` | name |  | 1.4 | — | The page box content is clipped to |
| `/PrintArea` | name |  | 1.4 | — | The page box printed |
| `/PrintClip` | name |  | 1.4 | — | The page box print is clipped to |
| `/PrintScaling` | name |  | 1.6 | — | Whether printing scales pages |
| `/Duplex` | name |  | 1.7 | — | Single or double-sided printing |
| `/PickTrayByPDFSize` | boolean |  | 1.7 | — | Choose the paper tray by page size |
| `/PrintPageRange` | array |  | 1.7 | — | The pages printed by default |
| `/NumCopies` | integer |  | 1.7 | — | How many copies to print |
