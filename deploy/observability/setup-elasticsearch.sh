#!/usr/bin/env bash
set -euo pipefail
url=http://elasticsearch:9200
for attempt in $(seq 1 120); do
  if curl --silent --fail "$url/_cluster/health?wait_for_status=yellow&timeout=5s" >/dev/null; then break; fi
  sleep 2
done
curl --silent --show-error --fail -X PUT "$url/_ilm/policy/habit-tracker-logs-7d" -H 'Content-Type: application/json' --data-binary @/setup/log-retention.json >/dev/null
curl --silent --show-error --fail -X PUT "$url/_index_template/habit-tracker-logs" -H 'Content-Type: application/json' --data-binary @/setup/log-index-template.json >/dev/null
echo 'Log retention policy and index template installed.'
