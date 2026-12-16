#!/bin/bash
# Build Annotate-to-Agent for macOS and install it to ~/Applications, with a login item.
#
#   mac/build-app.sh            build, install, start at login, (re)start it
#   mac/build-app.sh --build    build the .app into mac/build only
#
# Needs Xcode (or the command line tools) with Swift 6. The app is signed ad hoc, so macOS asks for
# Screen Recording permission again after each rebuild.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
app="$here/build/Annotate-to-Agent.app"
swift build -c release --package-path "$here" >/dev/null
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp "$(swift build -c release --package-path "$here" --show-bin-path)/AnnotateToAgent" "$app/Contents/MacOS/Annotate-to-Agent"
cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleIdentifier</key><string>com.fabiocolor.annotate-to-agent</string>
  <key>CFBundleName</key><string>Annotate-to-Agent</string>
  <key>CFBundleDisplayName</key><string>Annotate-to-Agent</string>
  <key>CFBundleExecutable</key><string>Annotate-to-Agent</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.1</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>CFBundleDocumentTypes</key><array><dict>
    <key>CFBundleTypeName</key><string>Image</string>
    <key>CFBundleTypeRole</key><string>Viewer</string>
    <key>LSHandlerRank</key><string>Alternate</string>
    <key>LSItemContentTypes</key><array><string>public.png</string><string>public.jpeg</string></array>
  </dict></array>
</dict></plist>
PLIST
codesign --force --sign - --identifier com.fabiocolor.annotate-to-agent "$app" >/dev/null
echo "built $app"
[ "${1:-}" = --build ] && exit 0

dest="$HOME/Applications/Annotate-to-Agent.app"
pkill -x Annotate-to-Agent 2>/dev/null || true
mkdir -p "$HOME/Applications"
rm -rf "$dest"
cp -R "$app" "$dest"
agent="$HOME/Library/LaunchAgents/com.fabiocolor.annotate-to-agent.plist"
mkdir -p "$(dirname "$agent")"
cat > "$agent" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>com.fabiocolor.annotate-to-agent</string>
  <key>ProgramArguments</key><array><string>/usr/bin/open</string><string>-a</string><string>$dest</string></array>
  <key>RunAtLoad</key><true/>
</dict></plist>
PLIST
launchctl bootout "gui/$(id -u)/com.fabiocolor.annotate-to-agent" 2>/dev/null || true
launchctl bootstrap "gui/$(id -u)" "$agent"
echo "installed $dest; it starts at login. Shortcut: Control-Option-Command-A"
