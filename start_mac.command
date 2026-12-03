#!/bin/bash
set -e
cd "$(dirname "$0")"

echo "=============================================="
echo " Building & Starting WorldLink4PServer Docker "
echo "=============================================="

docker compose up -d --build
echo ""
echo "伺服器已啟動！監控網頁： http://localhost:20100/"
echo "查看即時日誌（按 Ctrl+C 離開日誌，不影響伺服器執行）："
echo ""
docker compose logs -f
