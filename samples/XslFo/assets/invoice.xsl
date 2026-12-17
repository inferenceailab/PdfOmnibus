<?xml version="1.0" encoding="utf-8"?>
<!-- An invoice in XSL-FO: an A4 page master with a header and a "page x of y" footer, the seller's badge, a table
     whose header comes back on every page, and totals the stylesheet adds up. -->
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
  <xsl:output method="xml" indent="yes"/>

  <xsl:template match="/order">
    <fo:root font-family="Helvetica, sans-serif" font-size="9pt">
      <fo:layout-master-set>
        <fo:simple-page-master master-name="A4" page-width="210mm" page-height="297mm" margin="15mm 20mm">
          <fo:region-body margin-top="25mm" margin-bottom="12mm"/>
          <fo:region-before extent="20mm"/>
          <fo:region-after extent="8mm"/>
        </fo:simple-page-master>
      </fo:layout-master-set>

      <fo:page-sequence master-reference="A4">
        <fo:static-content flow-name="xsl-region-before">
          <fo:table table-layout="fixed" width="100%">
            <fo:table-column column-width="12mm"/>
            <fo:table-column column-width="proportional-column-width(1)"/>
            <fo:table-column column-width="60mm"/>
            <fo:table-body>
              <fo:table-row>
                <fo:table-cell><fo:block font-size="0pt"><fo:external-graphic src="url(badge.png)" content-width="10mm"/></fo:block></fo:table-cell>
                <fo:table-cell padding-left="3mm">
                  <fo:block font-size="14pt" font-weight="bold" color="#21547a"><xsl:value-of select="seller/@name"/></fo:block>
                  <fo:block><xsl:value-of select="seller/@street"/>, <xsl:value-of select="seller/@city"/></fo:block>
                </fo:table-cell>
                <fo:table-cell>
                  <fo:block text-align="end" font-size="14pt" font-weight="bold">INVOICE</fo:block>
                  <fo:block text-align="end">Number <xsl:value-of select="@number"/>, <xsl:value-of select="@date"/></fo:block>
                </fo:table-cell>
              </fo:table-row>
            </fo:table-body>
          </fo:table>
        </fo:static-content>
        <fo:static-content flow-name="xsl-region-after">
          <fo:block text-align="end" color="#555555" border-top="0.5pt solid #21547a" padding-top="2pt">
            Invoice <xsl:value-of select="@number"/> · page <fo:page-number/> of <fo:page-number-citation ref-id="end"/>
          </fo:block>
        </fo:static-content>

        <fo:flow flow-name="xsl-region-body">
          <fo:block font-weight="bold">Bill to</fo:block>
          <fo:block margin-bottom="8mm">
            <fo:block><xsl:value-of select="buyer/@name"/></fo:block>
            <fo:block><xsl:value-of select="buyer/@street"/></fo:block>
            <fo:block><xsl:value-of select="buyer/@city"/></fo:block>
          </fo:block>

          <fo:table table-layout="fixed" width="100%">
            <fo:table-column column-width="proportional-column-width(1)"/>
            <fo:table-column column-width="20mm"/>
            <fo:table-column column-width="25mm"/>
            <fo:table-column column-width="28mm"/>
            <fo:table-header>
              <fo:table-row font-weight="bold" background-color="#e8eef3">
                <fo:table-cell padding="2pt 4pt" border-bottom="1pt solid #21547a"><fo:block>Item</fo:block></fo:table-cell>
                <fo:table-cell padding="2pt 4pt" border-bottom="1pt solid #21547a"><fo:block text-align="end">Quantity</fo:block></fo:table-cell>
                <fo:table-cell padding="2pt 4pt" border-bottom="1pt solid #21547a"><fo:block text-align="end">Price</fo:block></fo:table-cell>
                <fo:table-cell padding="2pt 4pt" border-bottom="1pt solid #21547a"><fo:block text-align="end">Amount</fo:block></fo:table-cell>
              </fo:table-row>
            </fo:table-header>
            <fo:table-body>
              <xsl:for-each select="item">
                <fo:table-row>
                  <fo:table-cell padding="3pt 4pt" border-bottom="0.25pt solid #c8d2db"><fo:block><xsl:value-of select="@name"/></fo:block></fo:table-cell>
                  <fo:table-cell padding="3pt 4pt" border-bottom="0.25pt solid #c8d2db"><fo:block text-align="end"><xsl:value-of select="@quantity"/></fo:block></fo:table-cell>
                  <fo:table-cell padding="3pt 4pt" border-bottom="0.25pt solid #c8d2db"><fo:block text-align="end"><xsl:value-of select="format-number(@price, '0.00')"/></fo:block></fo:table-cell>
                  <fo:table-cell padding="3pt 4pt" border-bottom="0.25pt solid #c8d2db"><fo:block text-align="end"><xsl:value-of select="format-number(@quantity * @price, '0.00')"/></fo:block></fo:table-cell>
                </fo:table-row>
              </xsl:for-each>
            </fo:table-body>
          </fo:table>

          <xsl:call-template name="totals"/>
          <fo:block id="end"/>
        </fo:flow>
      </fo:page-sequence>
    </fo:root>
  </xsl:template>

  <!-- The subtotal, VAT and total: XSLT 1.0 has no sum of products, so the items are added up one by one. -->
  <xsl:template name="totals">
    <xsl:param name="items" select="item"/>
    <xsl:param name="sum" select="0"/>
    <xsl:choose>
      <xsl:when test="$items">
        <xsl:call-template name="totals">
          <xsl:with-param name="items" select="$items[position() > 1]"/>
          <xsl:with-param name="sum" select="$sum + $items[1]/@quantity * $items[1]/@price"/>
        </xsl:call-template>
      </xsl:when>
      <xsl:otherwise>
        <xsl:variable name="vat" select="round($sum * @vat) div 100"/>
        <fo:table table-layout="fixed" width="100%" margin-top="4mm" keep-together.within-page="always">
          <fo:table-column column-width="proportional-column-width(1)"/>
          <fo:table-column column-width="28mm"/>
          <fo:table-body>
            <fo:table-row>
              <fo:table-cell padding="2pt 4pt"><fo:block text-align="end">Subtotal</fo:block></fo:table-cell>
              <fo:table-cell padding="2pt 4pt"><fo:block text-align="end"><xsl:value-of select="format-number($sum, '0.00')"/></fo:block></fo:table-cell>
            </fo:table-row>
            <fo:table-row>
              <fo:table-cell padding="2pt 4pt"><fo:block text-align="end">VAT <xsl:value-of select="@vat"/>%</fo:block></fo:table-cell>
              <fo:table-cell padding="2pt 4pt"><fo:block text-align="end"><xsl:value-of select="format-number($vat, '0.00')"/></fo:block></fo:table-cell>
            </fo:table-row>
            <fo:table-row font-weight="bold">
              <fo:table-cell padding="2pt 4pt" border-top="1pt solid #21547a"><fo:block text-align="end">Total <xsl:value-of select="@currency"/></fo:block></fo:table-cell>
              <fo:table-cell padding="2pt 4pt" border-top="1pt solid #21547a"><fo:block text-align="end"><xsl:value-of select="format-number($sum + $vat, '0.00')"/></fo:block></fo:table-cell>
            </fo:table-row>
          </fo:table-body>
        </fo:table>
      </xsl:otherwise>
    </xsl:choose>
  </xsl:template>
</xsl:stylesheet>
