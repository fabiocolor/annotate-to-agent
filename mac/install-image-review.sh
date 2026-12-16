#!/bin/bash
# Add an image review shortcut to Annotate-to-Agent on the Mac, like scripts/Install-ImageReview.ps1.
#
#   mac/install-image-review.sh NAME SSH_HOST SOURCE_PATH REVIEW_FOLDER
#
# The menu bar menu then shows "Review NAME": it fetches the current copy of SSH_HOST:SOURCE_PATH,
# opens it in the editor, and Save review uploads the marked PNG and notes JSON to
# SSH_HOST:REVIEW_FOLDER. Any PNG or JPEG also opens with Finder's Open With → Annotate-to-Agent.
set -euo pipefail
[ $# -eq 4 ] || { sed -n 4p "$0" >&2; exit 2; }
name=$1 host=$2 source=$3 folder=$4
case $name in ''|*/*|.*) echo "The name must be a plain file name." >&2; exit 2 ;; esac
[[ $host =~ ^[a-zA-Z0-9][a-zA-Z0-9.-]*$ ]] || { echo "Invalid SSH host." >&2; exit 2; }
for path in "$source" "$folder"; do
  [[ $path =~ ^/([a-zA-Z0-9_.\ -]+/)*[a-zA-Z0-9_.\ -]+$ ]] || { echo "Invalid remote path: $path" >&2; exit 2; }
done
dir="$HOME/Library/Application Support/AnnotateToAgent/projects"
mkdir -p "$dir"
umask 077
python3 -c 'import json,sys; print(json.dumps({"host": sys.argv[1], "sourcePath": sys.argv[2], "reviewFolder": sys.argv[3]}, indent=2))' \
  "$host" "$source" "$folder" > "$dir/$name.json"
echo "added \"Review $name\" to the Annotate-to-Agent menu"
