#!/usr/bin/env bash
# Mechanik eines Story-Merges für den Lead (die Entscheidung bleibt beim Lead): geprüfte Branches mit --no-ff in den
# aktuellen Story-Kopf mergen, bei Änderungen an Code oder Tests die Hosttests unter Linux laufen lassen und nur bei
# Exit 0 per Fast-forward pushen. Nie --force, nie master/packages/cosmos.
#   story-merge.sh <story-branch> <branch> [<branch> …]
# Exit: 0 gepusht, 1 Aufruf, 3 Konflikt, 4 Hosttests rot, 5 Story inzwischen weitergelaufen (erneut aufrufen)
# Umgebung: MERGE_REPO (Klon, Standard ~/zehos), MERGE_WT (eigener Worktree, Standard ~/zehos-team/lead-merge),
#           MERGE_TEST_CMD (Standard: dotnet test … -warnaserror), MERGE_LOG (Testprotokoll)
set -uo pipefail
[ $# -ge 2 ] || { echo "Aufruf: story-merge.sh <story-branch> <branch> [<branch> …]" >&2; exit 1; }
story=$1; shift
case $story in story/*) ;; *) echo "nur story/*-Branches; $story nur per PR" >&2; exit 1 ;; esac
repo=${MERGE_REPO:-$HOME/zehos}
wt=${MERGE_WT:-$HOME/zehos-team/lead-merge}
test_cmd=${MERGE_TEST_CMD:-dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror}
log=${MERGE_LOG:-$wt.test.log}

# Zwei gleichzeitige Aufrufe teilten sich sonst den Worktree
exec 8>"$wt.lock"
flock -n 8 || { echo "story-merge läuft schon ($wt.lock)" >&2; exit 1; }
git -C "$repo" fetch -q origin "$story" "$@" || { echo "fetch gescheitert" >&2; exit 1; }
if [ ! -d "$wt" ]; then git -C "$repo" worktree prune; git -C "$repo" worktree add -q --detach "$wt" "origin/$story" || exit 1; fi
cd "$wt" || exit 1
[ "$(git rev-parse --show-toplevel)" = "$(pwd -P)" ] || { echo "$wt ist kein eigener Worktree" >&2; exit 1; }
git merge --abort 2>/dev/null
git checkout -q --detach "origin/$story" && git reset -q --hard "origin/$story" || exit 1
base=$(git rev-parse HEAD)
for b in "$@"; do
  if ! git merge -q --no-ff --no-edit "origin/$b" -m "Merge $b in $story"; then
    conflicts=$(git diff --name-only --diff-filter=U)
    git merge --abort 2>/dev/null
    [ -n "$conflicts" ] || { echo "Merge von $b gescheitert (kein Konflikt; Arbeitsbaum oder git-Identität prüfen)" >&2; exit 1; }
    echo "KONFLIKT beim Merge von $b:"; echo "$conflicts"; exit 3
  fi
done
changed=$(git diff --name-only "$base" HEAD)
if echo "$changed" | grep -qE '^(ProjektZeh|ProjektZeh\.Tests)/|\.(cs|csproj|props|targets)$|^global\.json$'; then
  start=$(date +%s)
  bash -c "$test_cmd" >"$log" 2>&1; code=$?
  summary=$(grep -aE 'gesamt:|total:|Passed!|Failed!|Bestanden!|Fehler!' "$log" | tail -1)
  echo "Hosttests: exit=$code in $(( $(date +%s) - start )) s ${summary}"
  [ $code -eq 0 ] || { echo "nicht gepusht (Log $log)"; exit 4; }
else
  echo "Hosttests übersprungen: kein Code und keine Tests geändert"
fi
git fetch -q origin "$story"
git merge-base --is-ancestor "origin/$story" HEAD || { echo "origin/$story ist weitergelaufen; erneut aufrufen"; exit 5; }
git push -q origin "HEAD:refs/heads/$story" || { echo "Push abgelehnt (Story vermutlich weitergelaufen); erneut aufrufen"; exit 5; }
echo "$story = $(git rev-parse --short HEAD) (+ $*)"
