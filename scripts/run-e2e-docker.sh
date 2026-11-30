#!/usr/bin/env bash
set -euo pipefail

PLAYWRIGHT_VERSION="1.52.0"
NETWORK_NAME="netwerk_default"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

echo "Running Netwerk Playwright E2E (v${PLAYWRIGHT_VERSION}) on network '${NETWORK_NAME}'..."

docker run --rm \
  --network "${NETWORK_NAME}" \
  -e CI=1 \
  -e DASHBOARD_URL="http://netwerk:5000" \
  -e USER_PROXY_URL="http://auth-proxy:80" \
  -e ADMIN_PROXY_URL="http://auth-proxy:81" \
  -v "${REPO_ROOT}/src/Netwerk.Dashboard:/work" \
  -w /work \
  "mcr.microsoft.com/playwright:v${PLAYWRIGHT_VERSION}-jammy" \
  npx playwright test
