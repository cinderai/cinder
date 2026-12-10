#!/usr/bin/env bash
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
units="$HOME/.config/systemd/user"
conf="$HOME/.config/cinder-auto-update"

mkdir -p "$units" "$HOME/.local/bin" "$conf"
install -m 0755 "$here/cinder-auto-update.sh" "$HOME/.local/bin/cinder-auto-update"
install -m 0644 "$here/cinder-auto-update.service" "$here/cinder-auto-update.timer" "$units/"
if [ ! -f "$conf/env" ]; then
    install -m 0600 "$here/env.example" "$conf/env"
    echo "wrote $conf/env from env.example, AUTO_UPDATE_ENABLED is 0"
fi
systemctl --user daemon-reload 2>/dev/null || true

echo "installed, NOT enabled. Read README.md, fill in $conf/env, then:"
echo "  cinder-auto-update --dry-run"
echo "  systemctl --user enable --now cinder-auto-update.timer"
