<?xml version="1.0" encoding="utf-8"?>
<!-- A report in XSL-FO with what reports use beyond an invoice: bookmarks and a linked table of contents, running
     headers from markers, footnotes, lists, and a table whose groups span rows, with a footer of totals. -->
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
  <xsl:output method="xml" indent="yes"/>
  <xsl:param name="font" select="'Helvetica'"/>

  <xsl:template match="/report">
    <fo:root font-family="{$font}" font-size="10pt">
      <fo:layout-master-set>
        <fo:simple-page-master master-name="A5" page-width="148mm" page-height="210mm" margin="12mm 14mm">
          <fo:region-body margin-top="12mm" margin-bottom="10mm"/>
          <fo:region-before extent="8mm"/>
          <fo:region-after extent="6mm"/>
        </fo:simple-page-master>
      </fo:layout-master-set>

      <!-- The outline: a bookmark per chapter. -->
      <fo:bookmark-tree>
        <fo:bookmark internal-destination="contents"><fo:bookmark-title>Contents</fo:bookmark-title></fo:bookmark>
        <xsl:for-each select="chapter">
          <fo:bookmark internal-destination="{@id}"><fo:bookmark-title><xsl:value-of select="@title"/></fo:bookmark-title></fo:bookmark>
        </xsl:for-each>
      </fo:bookmark-tree>

      <fo:page-sequence master-reference="A5">
        <!-- The chapter a page begins in, from the markers of the chapters' titles. -->
        <fo:static-content flow-name="xsl-region-before">
          <fo:block font-size="8pt" color="#555555" border-bottom="0.5pt solid #999999">
            <xsl:value-of select="@company"/> · <xsl:value-of select="@period"/> · <fo:retrieve-marker retrieve-class-name="chapter" retrieve-position="first-including-carryover"/>
          </fo:block>
        </fo:static-content>
        <fo:static-content flow-name="xsl-region-after">
          <fo:block font-size="8pt" text-align="end">Page <fo:page-number/></fo:block>
        </fo:static-content>
        <fo:static-content flow-name="xsl-footnote-separator">
          <fo:block><fo:leader leader-pattern="rule" leader-length="30%" rule-thickness="0.5pt"/></fo:block>
        </fo:static-content>

        <fo:flow flow-name="xsl-region-body">
          <fo:block font-size="18pt" font-weight="bold" color="#21547a" space-after="2pt"><xsl:value-of select="@title"/></fo:block>
          <fo:block space-after="14pt"><xsl:value-of select="@company"/>, <xsl:value-of select="@period"/></fo:block>

          <!-- Contents: each chapter a link, and the page it starts on. -->
          <fo:block id="contents" font-weight="bold" space-after="4pt">Contents</fo:block>
          <fo:table table-layout="fixed" width="100%">
            <fo:table-column column-width="proportional-column-width(1)"/>
            <fo:table-column column-width="12mm"/>
            <fo:table-body>
              <xsl:for-each select="chapter">
                <fo:table-row>
                  <fo:table-cell><fo:block><fo:basic-link internal-destination="{@id}" color="#21547a"><xsl:value-of select="@title"/></fo:basic-link></fo:block></fo:table-cell>
                  <fo:table-cell><fo:block text-align="end"><fo:page-number-citation ref-id="{@id}"/></fo:block></fo:table-cell>
                </fo:table-row>
              </xsl:for-each>
            </fo:table-body>
          </fo:table>
          <xsl:apply-templates select="chapter"/>
        </fo:flow>
      </fo:page-sequence>
    </fo:root>
  </xsl:template>

  <!-- A chapter is one block with its title's marker: a page it goes on to shows it in the header, as
       first-including-carryover retrieves it. -->
  <xsl:template match="chapter">
    <fo:block>
      <fo:marker marker-class-name="chapter"><xsl:value-of select="@title"/></fo:marker>
      <fo:block id="{@id}" font-size="14pt" font-weight="bold" color="#21547a" space-before="16pt" space-after="6pt" keep-with-next="always">
        <xsl:value-of select="@title"/>
      </fo:block>
      <xsl:apply-templates/>
    </fo:block>
  </xsl:template>

  <xsl:template match="para">
    <fo:block space-after="6pt" text-align="justify"><xsl:apply-templates/></fo:block>
  </xsl:template>

  <!-- A footnote, numbered through the report. -->
  <xsl:template match="note">
    <xsl:variable name="number"><xsl:number level="any" count="note"/></xsl:variable>
    <fo:footnote>
      <fo:inline font-size="7pt">[<xsl:value-of select="$number"/>]</fo:inline>
      <fo:footnote-body>
        <fo:block font-size="8pt" space-before="2pt">[<xsl:value-of select="$number"/>] <xsl:apply-templates/></fo:block>
      </fo:footnote-body>
    </fo:footnote>
  </xsl:template>

  <xsl:template match="link">
    <fo:basic-link internal-destination="{@to}" color="#21547a"><xsl:apply-templates/></fo:basic-link>
  </xsl:template>

  <xsl:template match="web">
    <fo:basic-link external-destination="url('{@href}')" color="#21547a"><xsl:apply-templates/></fo:basic-link>
  </xsl:template>

  <xsl:template match="list">
    <fo:list-block provisional-distance-between-starts="12pt" space-after="6pt">
      <xsl:for-each select="item">
        <fo:list-item space-after="2pt">
          <fo:list-item-label end-indent="label-end()"><fo:block>•</fo:block></fo:list-item-label>
          <fo:list-item-body start-indent="body-start()"><fo:block><xsl:apply-templates/></fo:block></fo:list-item-body>
        </fo:list-item>
      </xsl:for-each>
    </fo:list-block>
  </xsl:template>

  <!-- Sales by line: each line's name spans its products' rows; the footer sums them up. -->
  <xsl:template match="table">
    <fo:table table-layout="fixed" width="100%" space-after="8pt" font-size="9pt">
      <fo:table-column column-width="24%"/>
      <fo:table-column column-width="42%"/>
      <fo:table-column column-width="16%"/>
      <fo:table-column column-width="18%"/>
      <fo:table-header font-weight="bold" background-color="#dde6ee">
        <fo:table-row>
          <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block>Line</fo:block></fo:table-cell>
          <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block>Product</fo:block></fo:table-cell>
          <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block text-align="end">Quantity</fo:block></fo:table-cell>
          <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block text-align="end">Amount (€)</fo:block></fo:table-cell>
        </fo:table-row>
      </fo:table-header>
      <fo:table-footer font-weight="bold">
        <fo:table-row>
          <fo:table-cell number-columns-spanned="3" border="0.5pt solid #999999" padding="2pt"><fo:block>Total</fo:block></fo:table-cell>
          <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block text-align="end"><xsl:value-of select="format-number(sum(group/line/@amount), '#,##0')"/></fo:block></fo:table-cell>
        </fo:table-row>
      </fo:table-footer>
      <fo:table-body>
        <xsl:for-each select="group">
          <xsl:for-each select="line">
            <fo:table-row>
              <xsl:if test="position() = 1">
                <fo:table-cell number-rows-spanned="{count(../line)}" border="0.5pt solid #999999" padding="2pt" background-color="#f2f5f8">
                  <fo:block font-weight="bold"><xsl:value-of select="../@name"/></fo:block>
                </fo:table-cell>
              </xsl:if>
              <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block><xsl:value-of select="@product"/></fo:block></fo:table-cell>
              <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block text-align="end"><xsl:value-of select="format-number(@quantity, '#,##0')"/></fo:block></fo:table-cell>
              <fo:table-cell border="0.5pt solid #999999" padding="2pt"><fo:block text-align="end"><xsl:value-of select="format-number(@amount, '#,##0')"/></fo:block></fo:table-cell>
            </fo:table-row>
          </xsl:for-each>
        </xsl:for-each>
      </fo:table-body>
    </fo:table>
  </xsl:template>

</xsl:stylesheet>
