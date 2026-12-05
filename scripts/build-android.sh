#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
: "${ANDROID_HOME:?Set ANDROID_HOME to an Android SDK installation}"
: "${JAVA17_HOME:?Set JAVA17_HOME to a JDK 17 installation for gomobile}"
: "${JAVA21_HOME:?Set JAVA21_HOME to a JDK 21 installation for Gradle}"
BUILD_DIR="$ROOT/build/core"
mkdir -p "$BUILD_DIR" "$ROOT/app/libs"
if [ ! -d "$BUILD_DIR/sing-box/.git" ]; then
  git clone https://github.com/SagerNet/sing-box.git "$BUILD_DIR/sing-box"
fi
cd "$BUILD_DIR/sing-box"
git checkout --detach 628cb31ffa79cffffd34c2f9cde6cae044e4fc12
cp "$ROOT/core-patches/simple_urltest.go" experimental/libbox/simple_urltest.go
export JAVA_HOME="$JAVA17_HOME"
export GOPROXY="${GOPROXY:-https://proxy.golang.org|direct}"
export PATH="$JAVA_HOME/bin:$(go env GOPATH)/bin:$PATH"
go install github.com/sagernet/gomobile/cmd/gomobile@v0.1.12
go install github.com/sagernet/gomobile/cmd/gobind@v0.1.12
go run ./cmd/internal/build_libbox -target android
cp libbox.aar "$ROOT/app/libs/libbox.aar"
cp libbox-legacy.aar "$ROOT/app/libs/libbox-legacy.aar"
cd "$ROOT"
export JAVA_HOME="$JAVA21_HOME"
export PATH="$JAVA_HOME/bin:$PATH"
bash ./gradlew :app:assembleOtherDebug :app:lintOtherDebug --console=plain
printf '\nAPK files: %s\n' "$ROOT/app/build/outputs/apk/other/debug/"
