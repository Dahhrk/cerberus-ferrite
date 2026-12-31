#!/bin/sh
# cerberus-ferrite installer for bare metal servers.
# Run from the Rust server root (the folder containing RustDedicated):
#   curl -sL https://raw.githubusercontent.com/Dahhrk/cerberus-ferrite/master/scripts/install.sh | sh
set -e

if [ ! -d bin ]; then
  echo "error: no bin/ folder here - run this from the Rust server root" >&2
  exit 1
fi

mkdir -p preload
curl -sL -o preload/Cerberus.Ferrite.Preloader.dll \
  "https://github.com/Dahhrk/cerberus-ferrite/releases/latest/download/Cerberus.Ferrite.Preloader.dll"

if [ ! -s preload/Cerberus.Ferrite.Preloader.dll ] || [ "$(head -c 2 preload/Cerberus.Ferrite.Preloader.dll)" != "MZ" ]; then
  echo "error: download failed or not a binary (github outage or bad redirect)" >&2
  rm -f preload/Cerberus.Ferrite.Preloader.dll
  exit 1
fi

echo "installed preload/Cerberus.Ferrite.Preloader.dll"
echo ""
echo "restart the server, then verify in console output:"
echo "  [preload Cerberus.Ferrite.Preloader] metrics listening on 127.0.0.1:28099"
echo ""
echo "optional environment:"
echo "  CERBERUS_PORT=28099      metrics port"
echo "  CERBERUS_BIND=127.0.0.1  bind address (keep loopback unless scraping remotely)"
echo "  CERBERUS_SPIKE_MS=50     spike event threshold in milliseconds"
