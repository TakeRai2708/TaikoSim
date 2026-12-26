#!/usr/bin/env bash
# iPad のお試しアプリ。使い方：./mobile/ProbeIos/build.sh [install|unsigned]（説明は README.md）
exec bash "$(dirname "$0")/../SharedIos/build.sh" "$(dirname "$0")/TakeTaiko.Probe.iOS.csproj" "$@"
