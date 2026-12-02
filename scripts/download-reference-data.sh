#!/usr/bin/env bash
# Downloads the OpenTravelData reference data the Api loads: its airports, and the names of the
# carriers (Google names the carrier flying a segment, never its code).
#
#   scripts/download-reference-data.sh          # the latest data (master)
#   scripts/download-reference-data.sh <ref>    # a given commit, tag or branch of opentraveldata,
#                                               # the same for both files
#
# Data: OpenTravelData, https://github.com/opentraveldata/opentraveldata, licensed CC BY 4.0.
#
# The files are taken whole: what counts as an airport, which name means which carrier, is decided
# by the Api, where it is tested. They land next to the Api project, which copies them to its
# output, and are not committed.
set -euo pipefail

ref="${1:-master}"
directory="$(cd "$(dirname "$0")/.." && pwd)/src/Api/ReferenceData"
mkdir -p "$directory"

# Every partial file is removed on exit, whatever ends the script: `set -e` leaves a function
# without running its RETURN trap. Once moved into place, a partial no longer exists.
partials=()
trap 'rm -f "${partials[@]}"' EXIT

# download <file> <first column of its header>
download() {
    local file="$1" first_column="$2"
    local url="https://raw.githubusercontent.com/opentraveldata/opentraveldata/${ref}/opentraveldata/${file}"
    local destination="${directory}/${file}"
    local partial
    partial="$(mktemp "${destination}.XXXXXX")"
    partials+=("$partial")

    curl --fail --silent --show-error --location --output "$partial" "$url"

    # A page of error, or a moved file, would not start with the expected header.
    if [[ "$(head -n 1 "$partial")" != "${first_column}^"* ]]; then
        echo "Unexpected content from $url: the first line is not the OpenTravelData header." >&2
        return 1
    fi

    # mktemp creates the file for its owner alone; the Api may run as another user, in an image.
    chmod 644 "$partial"
    # Moved in one step: an interrupted download never leaves half a file for the Api to load.
    mv "$partial" "$destination"
    echo "OpenTravelData (${ref}): $(($(wc -l < "$destination") - 1)) rows in ${destination}"
}

download optd_por_public.csv iata_code
download optd_airlines.csv pk
