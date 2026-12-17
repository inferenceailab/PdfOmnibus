# OpenJPEG's opj_compress and opj_decompress, with Pillow, numpy and glymur (OpenJPEG's library from Python), for
# tools/fixtures/make_jpx_fixtures.py and tools/corpus/compare_jpx.py.
FROM python:3.13-slim-trixie
RUN apt-get update && apt-get install -y --no-install-recommends libopenjp2-tools && rm -rf /var/lib/apt/lists/*
RUN pip install --no-cache-dir pillow numpy glymur packaging lxml
WORKDIR /work
