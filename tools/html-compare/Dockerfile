# WeasyPrint 70.0, the reference tools/html-compare measures PdfOmnibus's HTML against (docs/research/html-to-pdf.md, 3).
#     docker build -t pdfomnibus-html-ref tools/html-compare
FROM python:3.13-slim-trixie@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      libpango-1.0-0 libpangoft2-1.0-0 libharfbuzz-subset0 \
      fonts-liberation fonts-dejavu-core \
 && rm -rf /var/lib/apt/lists/*
RUN pip install --no-cache-dir weasyprint==70.0
WORKDIR /work
