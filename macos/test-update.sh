#!/bin/bash
# Pour l'intégration continue : une fausse publication 99.0 (la même image disque) doit s'installer seule, une seule fois.
set -euo pipefail
[ -n "${CI:-}" ] || { echo "Ce script modifie les réglages de Gaugee : il est réservé à une machine de test."; exit 1; }
cd "$(dirname "$0")"
app=/Applications/Gaugee.app
settings="$HOME/Library/Application Support/Gaugee/settings.json"
work=$(mktemp -d)
cp Gaugee-*.dmg "$work/Gaugee-99.0.dmg"
sum=$(shasum -a 256 "$work/Gaugee-99.0.dmg" | cut -d' ' -f1)
cat > "$work/latest.json" <<JSON
{"tag_name":"v99.0","html_url":"https://github.com/","assets":[{"name":"Gaugee-99.0.dmg","digest":"sha256:$sum","browser_download_url":"file://$work/Gaugee-99.0.dmg"}]}
JSON
mkdir -p "$(dirname "$settings")"
echo '{"autoUpdate":true}' > "$settings"
launchctl setenv GAUGEE_UPDATE_URL "file://$work/latest.json"
trap 'launchctl unsetenv GAUGEE_UPDATE_URL; pkill -x Gaugee || true' EXIT

file=$(stat -f %i "$app/Contents/MacOS/Gaugee")
open "$app" --args --tray
for _ in $(seq 60); do
    sleep 1
    [ "$(stat -f %i "$app/Contents/MacOS/Gaugee" 2>/dev/null)" != "$file" ] && break
done
cat "$settings"; echo
[ "$(stat -f %i "$app/Contents/MacOS/Gaugee")" != "$file" ] || { echo "Échec : l'app n'a pas été remplacée"; exit 1; }
echo "ok  app remplacée"
codesign --verify --strict "$app"
file=$(stat -f %i "$app/Contents/MacOS/Gaugee")
sleep 10
new=$(pgrep -x Gaugee) || { echo "Échec : l'app n'a pas été relancée"; exit 1; }
ps -o args= -p "$new" | grep -q -- --tray
echo "ok  app relancée dans la barre des menus"
sleep 15
[ "$(pgrep -x Gaugee)" = "$new" ] && [ "$(stat -f %i "$app/Contents/MacOS/Gaugee")" = "$file" ] || { echo "Échec : installée en boucle"; exit 1; }
grep -q '"updateTried":"99.0"' "$settings"
echo "ok  pas de seconde tentative"
