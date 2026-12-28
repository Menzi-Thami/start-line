#!/usr/bin/env bash
# Installs one Playwright browser with its system packages, on a GitHub runner, from the client folder.
# Ubuntu's package server sometimes sends 55 MB at 70 kB/s, which held a job for 14 minutes. The packages it sent are kept
# (see .github/actions/install-browser), so only the first run on a new runner image depends on it.
set -euo pipefail

engine=$1
kept="$HOME/.cache/browser-packages"
apt=/var/cache/apt/archives

if compgen -G "$kept/*.deb" > /dev/null; then
  if sudo dpkg --install "$kept"/*.deb > /dev/null; then
    echo "Installed $(ls "$kept"/*.deb | wc -l) kept system packages."
    npx playwright install "$engine"
    exit 0
  fi
  echo "The kept system packages didn't install. Fetching them again."
fi

echo 'APT::Keep-Downloaded-Packages "true";' | sudo tee /etc/apt/apt.conf.d/99keep-packages > /dev/null
sudo rm -f "$apt"/*.deb
npx playwright install --with-deps "$engine"
mkdir -p "$kept"
if compgen -G "$apt/*.deb" > /dev/null; then cp "$apt"/*.deb "$kept"/; fi
echo "Kept $(find "$kept" -name '*.deb' | wc -l) system packages for next time."
