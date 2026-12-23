#!/usr/bin/env bash
# Search the server's logs of the last 30 days (docs/SPRINT-18.md). Run AS fursevenpos. Times are Philippine time.
#   tm-logs.sh                          warnings and errors of the last 24 hours
#   tm-logs.sh 4bf92f3577b34da6         everything about one request: the reference from an error page
#   tm-logs.sh timeout --since 7d       lines with this word (all words must be there; capitals don't matter)
#   tm-logs.sh --all --since 30m        every line, also the ordinary ones
#   tm-logs.sh --service portal         only one part: api, portal or provider
#   tm-logs.sh --full ...               with the whole technical text of each error
# --since takes 30m, 12h, 7d or a date such as 2026-12-23. --last 500 shows more lines (usually the newest 100).
set -euo pipefail
export DOCKER_HOST=${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/docker.sock}
IMAGE=${TM_LOG_IMAGE:-postgres:17}   # already on the server; only its shell is used

case ${1:-} in -h | --help) sed -n '2,10p' "$0"; exit 0 ;; esac
mounts=()
for part in api portal provider; do
  if docker volume inspect "tm-$part-logs" >/dev/null 2>&1; then mounts+=(-v "tm-$part-logs:/l/$part:ro"); fi
done
((${#mounts[@]})) || { echo "No log files yet: run install.sh of this version first."; exit 1; }

docker run --rm --network none "${mounts[@]}" --entrypoint sh "$IMAGE" -c 'cat /l/*/*.json 2>/dev/null || true' | python3 -I -c '
import argparse, datetime as d, heapq, json, re, sys
PH = d.timezone(d.timedelta(hours=8))
p = argparse.ArgumentParser(prog="tm-logs.sh")
p.add_argument("words", nargs="*")
p.add_argument("--since")
p.add_argument("--service", choices=["api", "portal", "provider"])
p.add_argument("--all", action="store_true")
p.add_argument("--full", action="store_true")
p.add_argument("--last", type=int, default=100)
a = p.parse_intermixed_args()
now = d.datetime.now(PH)
wanted = a.since or ("30d" if a.words else "24h")
m = re.fullmatch(r"(\d+)([mhd])", wanted)
if m:
    since = now - d.timedelta(minutes=int(m[1]) * {"m": 1, "h": 60, "d": 1440}[m[2]])
else:
    try:
        since = d.datetime.strptime(wanted, "%Y-%m-%d").replace(tzinfo=PH)
    except ValueError:
        sys.exit("--since takes 30m, 12h, 7d or a date such as 2026-12-23")
words = [w.lower() for w in a.words]
clean = lambda t: "".join(c if c.isprintable() or c == "\n" else " " for c in t)  # a visitor can put anything in an address
def lines():
    for n, line in enumerate(sys.stdin):
        if not all(w in line.lower() for w in words):
            continue
        try:
            e = json.loads(line)
            at = d.datetime.fromisoformat(re.sub(r"\.\d+", "", e["@t"]).replace("Z", "+00:00"))
        except (ValueError, KeyError, TypeError):
            continue  # a line cut off by a power loss
        if at < since or (a.service and e.get("Service") != a.service):
            continue
        if not (words or a.all or e.get("@l") in ("Warning", "Error", "Fatal")):
            continue
        yield at, n, e
found = heapq.nlargest(a.last, lines(), key=lambda x: x[:2])
for at, _, e in reversed(found):
    print(at.astimezone(PH).strftime("%b %d %H:%M:%S"), str(e.get("Service", "?")).ljust(8), str(e.get("@l", "Info")).ljust(7),
          clean(str(e.get("@m", ""))).replace("\n", " ")[:400], "[" + str(e["@tr"])[:16] + "]" if e.get("@tr") else "")
    if e.get("@x"):
        x = clean(str(e["@x"])).split("\n")
        print("\n".join("    " + l for l in (x if a.full else x[:1])))
print(f"({len(found)} lines since {since:%b %d %H:%M})" if found else f"Nothing found since {since:%b %d %H:%M}.")
' "$@"
