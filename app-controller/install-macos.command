#!/bin/zsh
set -euo pipefail
if [[ $# != 1 || ! -d "$1/Contents/MacOS" ]]; then
  print -u2 "Usage: install-macos.command /absolute/path/to/JobSearchControlPanel.app"
  exit 2
fi
APP_SOURCE="$1"
APP_CANONICAL="$HOME/Applications/JobSearchControlPanel.app"
if /bin/ps -axo command= | /usr/bin/grep -Fqx "$APP_CANONICAL/Contents/MacOS/JobSearchControlPanelMac"; then
  print -u2 "Close Job Search Control Panel before installing. The scan worker can continue."
  exit 1
fi
mkdir -p "$HOME/Applications" "$HOME/Library/Application Support/JobSearchControlPanel/app-backups"
STAGE=$(mktemp -d "$HOME/Applications/.JobSearchControlPanel.stage.XXXXXX")
BACKUP=$(mktemp -d "$HOME/Library/Application Support/JobSearchControlPanel/app-backups/update-$(date +%Y%m%d-%H%M%S).XXXXXX")
OLD_MOVED=0
NEW_MOVED=0
COMMITTED=0
function cleanup() {
  local result=$?
  trap - EXIT INT TERM HUP
  if (( ! COMMITTED )); then
    if (( NEW_MOVED )); then mv "$APP_CANONICAL" "$BACKUP/unsuccessful-update.app" || true; fi
    if (( OLD_MOVED )); then mv "$BACKUP/JobSearchControlPanel.app" "$APP_CANONICAL" || print -u2 "Restore required from $BACKUP"; fi
  fi
  if [[ -d "$STAGE" ]]; then rmdir "$STAGE" 2>/dev/null || true; fi
  exit $result
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP
codesign --verify --deep --strict "$APP_SOURCE"
ditto --norsrc --noextattr "$APP_SOURCE" "$STAGE/JobSearchControlPanel.app"
codesign --verify --deep --strict "$STAGE/JobSearchControlPanel.app"
diff -rq "$APP_SOURCE" "$STAGE/JobSearchControlPanel.app"
if [[ -e "$APP_CANONICAL" || -L "$APP_CANONICAL" ]]; then
  mv "$APP_CANONICAL" "$BACKUP/JobSearchControlPanel.app"
  OLD_MOVED=1
fi
mv "$STAGE/JobSearchControlPanel.app" "$APP_CANONICAL"
NEW_MOVED=1
codesign --verify --deep --strict "$APP_CANONICAL"
SHORTCUT="$HOME/Desktop/JobSearchControlPanel.app"
if [[ -d "$HOME/Desktop" && ! -e "$SHORTCUT" && ! -L "$SHORTCUT" ]]; then ln -s "$APP_CANONICAL" "$SHORTCUT"; fi
COMMITTED=1
print "Installed and verified: $APP_CANONICAL"
print "Persistent previous-app backup: $BACKUP"
