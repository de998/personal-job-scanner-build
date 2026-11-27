#!/bin/zsh
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "$0")" && pwd)"
MODE="${1:---install}"
BUILD_ROOT="${JOB_SEARCH_APP_BUILD_ROOT:-$(mktemp -d /private/tmp/JobSearchControlPanelBuild.XXXXXX)}"
APP_TEMP="$BUILD_ROOT/JobSearchControlPanel.app"
DOTNET_PATH="$(command -v dotnet 2>/dev/null || true)"
if [[ -z "$DOTNET_PATH" ]]; then DOTNET_PATH="/usr/local/share/dotnet/dotnet"; fi
if [[ "$MODE" != "--install" && "$MODE" != "--build-only" ]]; then
  print "Usage: build-macos.command [--install | --build-only]"
  exit 2
fi
mkdir -p "$BUILD_ROOT" /private/tmp/jobsearch-nuget-packages /private/tmp/jobsearch-nuget-http-cache
HOME=/private/tmp/jobsearch-build-home \
DOTNET_CLI_HOME=/private/tmp/jobsearch-dotnet-cli \
NUGET_PACKAGES=/private/tmp/jobsearch-nuget-packages \
NUGET_HTTP_CACHE_PATH=/private/tmp/jobsearch-nuget-http-cache \
"$DOTNET_PATH" publish "$PROJECT_DIR/JobSearchControlPanelMac.csproj" \
  -c Release -r osx-arm64 --self-contained true --ignore-failed-sources \
  -p:PublishAot=true -p:StripSymbols=true -p:UseAppHost=true \
  -p:NuGetAudit=false -p:UsedAvaloniaProducts= \
  --output "$BUILD_ROOT/publish"
if [[ -e "$APP_TEMP" ]]; then mv "$APP_TEMP" "$BUILD_ROOT/previous-staging-$(date +%Y%m%d-%H%M%S).app"; fi
mkdir -p "$APP_TEMP/Contents/MacOS" "$APP_TEMP/Contents/Resources"
ditto --norsrc --noextattr "$BUILD_ROOT/publish" "$APP_TEMP/Contents/MacOS"
cp "$PROJECT_DIR/Info.plist" "$APP_TEMP/Contents/Info.plist"
cp "$PROJECT_DIR/Resources/JobSearchIcon.icns" "$APP_TEMP/Contents/Resources/JobSearchIcon.icns"
xattr -cr "$APP_TEMP"
codesign --force --deep --sign - "$APP_TEMP"
codesign --verify --deep --strict "$APP_TEMP"
if [[ "$MODE" == "--install" ]]; then
  /bin/zsh -f "$PROJECT_DIR/install-macos.command" "$APP_TEMP"
else
  print "Built only; installed app unchanged: $APP_TEMP"
fi
