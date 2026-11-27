#!/bin/bash
# Segmented parallel downloader for flaky proxies (curl + HTTP range).
# Usage: segdl.sh <url> <total_size> <outfile> <parts_dir> [nparts] [parallel]
set -u
URL="$1"; TOTAL="$2"; OUT="$3"; DIR="$4"; N="${5:-12}"; PAR="${6:-8}"

CHUNK=$(( (TOTAL + N - 1) / N ))
pids=()

download_part() {
  local i="$1" start="$2" end="$3"
  local want=$(( end - start + 1 ))
  local f="$DIR/part_$(printf '%03d' "$i")"
  local tries=0
  while :; do
    local have=0
    [ -f "$f" ] && have=$(stat -c %s "$f")
    if [ "$have" -ge "$want" ]; then echo "part $i ok ($have)"; return 0; fi
    tries=$(( tries + 1 ))
    [ "$tries" -gt 60 ] && { echo "part $i FAILED after 60 tries"; return 1; }
    # resume from current size within the range
    curl -sL --connect-timeout 15 --max-time 300 \
      -r "$(( start + have ))-$end" "$URL" >> "$f" 2>/dev/null
  done
}

for (( i=0; i<N; i++ )); do
  start=$(( i * CHUNK ))
  end=$(( start + CHUNK - 1 ))
  [ "$end" -ge "$TOTAL" ] && end=$(( TOTAL - 1 ))
  [ "$start" -ge "$TOTAL" ] && break
  while [ "$(jobs -rp | wc -l)" -ge "$PAR" ]; do sleep 1; done
  download_part "$i" "$start" "$end" &
done
wait

# verify
total_ok=0
for f in "$DIR"/part_*; do total_ok=$(( total_ok + $(stat -c %s "$f") )); done
echo "downloaded bytes: $total_ok / $TOTAL"
if [ "$total_ok" -ne "$TOTAL" ]; then echo "SIZE MISMATCH"; exit 1; fi
cat "$DIR"/part_* > "$OUT"
echo "assembled $OUT"
