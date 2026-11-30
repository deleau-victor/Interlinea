#!/usr/bin/env bash
# Downloads the OpenTravelData points of reference, from which the Api loads its airport catalog.
#
#   scripts/download-airports.sh            # the latest data (master)
#   scripts/download-airports.sh <ref>     # a given commit, tag or branch of opentraveldata
#
# Data: OpenTravelData, https://github.com/opentraveldata/opentraveldata, licensed CC BY 4.0.
#
# The file is taken whole: what counts as an airport is decided by the Api, where it is tested.
# It lands next to the Api project, which copies it to its output, and is not committed.
set -euo pipefail

ref="${1:-master}"
url="https://raw.githubusercontent.com/opentraveldata/opentraveldata/${ref}/opentraveldata/optd_por_public.csv"
destination="$(cd "$(dirname "$0")/.." && pwd)/src/Api/ReferenceData/optd_por_public.csv"

mkdir -p "$(dirname "$destination")"
partial="$(mktemp "${destination}.XXXXXX")"
trap 'rm -f "$partial"' EXIT

curl --fail --silent --show-error --location --output "$partial" "$url"

# A page of error, or a moved file, would not start with the expected header.
header="$(head -n 1 "$partial")"
if [[ "$header" != iata_code^* ]]; then
    echo "Unexpected content from $url: the first line is not the OpenTravelData header." >&2
    exit 1
fi

# mktemp creates the file for its owner alone; the Api may run as another user, in an image.
chmod 644 "$partial"
# Moved in one step: an interrupted download never leaves half a file for the Api to load.
mv "$partial" "$destination"
trap - EXIT
echo "OpenTravelData (${ref}): $(($(wc -l < "$destination") - 1)) points of reference in ${destination}"
