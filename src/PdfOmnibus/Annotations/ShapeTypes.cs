namespace PdfOmnibus.Annotations;

/// <summary>How a line or polyline annotation ends (ISO 32000-1, 12.5.6.7, table 176).</summary>
public enum PdfLineEnding
{
    /// <summary>No ending.</summary>
    None,

    /// <summary>A square around the end point.</summary>
    Square,

    /// <summary>A circle around the end point.</summary>
    Circle,

    /// <summary>A diamond around the end point.</summary>
    Diamond,

    /// <summary>Two short lines meeting at the end point: an arrow head.</summary>
    OpenArrow,

    /// <summary>A triangle closed at the end point: a filled arrow head with an interior color.</summary>
    ClosedArrow,

    /// <summary>A short line across the end point.</summary>
    Butt,

    /// <summary>An open arrow head pointing back along the line.</summary>
    ROpenArrow,

    /// <summary>A closed arrow head pointing back along the line.</summary>
    RClosedArrow,

    /// <summary>A short slanted line through the end point.</summary>
    Slash,
}

/// <summary>The standard rubber stamps (12.5.6.12), drawn as their words in a frame.</summary>
public enum PdfStampName
{
    /// <summary>APPROVED, in green.</summary>
    Approved,

    /// <summary>EXPERIMENTAL.</summary>
    Experimental,

    /// <summary>NOT APPROVED, in red.</summary>
    NotApproved,

    /// <summary>AS IS.</summary>
    AsIs,

    /// <summary>EXPIRED, in red.</summary>
    Expired,

    /// <summary>NOT FOR PUBLIC RELEASE, in red.</summary>
    NotForPublicRelease,

    /// <summary>CONFIDENTIAL, in red.</summary>
    Confidential,

    /// <summary>FINAL, in green.</summary>
    Final,

    /// <summary>SOLD, in green.</summary>
    Sold,

    /// <summary>DEPARTMENTAL.</summary>
    Departmental,

    /// <summary>FOR COMMENT.</summary>
    ForComment,

    /// <summary>TOP SECRET, in red.</summary>
    TopSecret,

    /// <summary>DRAFT, the usual one.</summary>
    Draft,

    /// <summary>FOR PUBLIC RELEASE, in green.</summary>
    ForPublicRelease,
}
