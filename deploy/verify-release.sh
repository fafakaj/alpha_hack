#!/usr/bin/env bash
# End-to-end release drill. Run on a Docker CI runner with the repository history.
set -euo pipefail
umask 077
cd "$(dirname "$0")/.."
previous=27ceaa8a938b6736dba167a29517768eff1041ac
git cat-file -e "$previous^{commit}"
docker info >/dev/null
tmp=$(mktemp -d)
project="ops-$(cat /proc/sys/kernel/random/uuid)"
restored="$project-restored"
private_env=$(python3 deploy/storage/create-policy.py --release "$tmp")
source "$private_env"
source deploy/backup/release-fixture.sh
export COMPOSE_PROFILES="" WEB_BIND=127.0.0.1 BANK_BIND=127.0.0.1 WEB_PORT=0 BANK_PORT=0 API_PORT=0
export PUBLIC_HTTP_PORT=0 PUBLIC_TLS_PORT=0 BANK_HTTP_PORT=0
public=https://public.release.test
bank=https://bank.release.test
export VITE_PUBLIC_URL=$public VITE_BANK_URL=$bank BANK_TLS_ORIGIN=$bank
export PUBLIC_TLS_DIR="$tmp/public" BANK_TLS_DIR="$tmp/bank" PUBLIC_ACME_WEBROOT="$tmp/acme"
mkdir "$PUBLIC_ACME_WEBROOT"
create_test_certs
octet=$((RANDOM % 250 + 1))
export COMPOSE_SUBNET="10.200.$octet.0/24" WEB_PROXY_IP="10.200.$octet.250"
export BANK_SUBNET="10.201.$octet.0/24" BANK_PROXY_IP="10.201.$octet.250" BANK_LOCAL_CIDR="10.201.$octet.1/32"
cat > "$tmp/drill.yml" <<'YAML'
services:
  prometheus:
    ports: ["127.0.0.1::9090"]
YAML
compose=(docker compose --env-file "$private_env" -f docker-compose.yml -f deploy/compose.release.yml -f deploy/compose.tls.yml -f "$tmp/drill.yml")
dc=("${compose[@]}" -p "$project")
dr=("${compose[@]}" -p "$restored")
# Only the fixture phase uses this upstream registry and the historical API image.
cat > "$tmp/previous.yml" <<YAML
x-previous: &previous {image: "$project-previous", pull_policy: never}
services:
  mock-external:
    volumes:
      - ./seed/personas.json:/app/seed/personas.json:ro
  api-client: *previous
  api-agent: *previous
  api-bank: *previous
  worker: *previous
YAML
old=("${dc[@]}" -f "$tmp/previous.yml")
cleanup() {
    "${dr[@]}" down -v --rmi local >/dev/null
    "${dc[@]}" --profile obs down -v --rmi local >/dev/null
    docker image rm "$project-previous" >/dev/null 2>&1 || true
    rm -rf -- "$tmp"
}
trap cleanup EXIT

# An older application creates a real schema one migration behind the current release.
git archive "$previous" backend seed | docker build --target api -f backend/Dockerfile -t "$project-previous" - >/dev/null
"${dc[@]}" up --build -d --wait --wait-timeout 300
sql() { "${dc[@]}" exec -T postgres psql -XqAt -v ON_ERROR_STOP=1 -U alfa -d "$1" "${@:2}"; }
check_gateways dc
test "$(sql alfa -c 'SELECT count(*) FROM loan_applications')" = 0
"${tls[@]}" --fail "$public/api/v1/companies" | jq -e '. == []' >/dev/null
test "$("${tls[@]}" -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    -d '{"login":"analyst","password":"alfa-demo"}' "$bank/api/v1/backoffice/login")" = 401
token=$(bank_login)
test "$("${tls[@]}" -o /dev/null -w '%{http_code}' -X POST -H "Authorization: Bearer $token" \
    "$bank/api/v1/demo/reset")" = 404
echo "Clean install, both TLS certificates, redirects, HSTS and disabled demo verified"

"${dc[@]}" --profile obs up -d --no-deps prometheus
prom=http://$("${dc[@]}" --profile obs port prometheus 9090)
await_query() {
    local query=$1
    for ((i=0; i<90; i++)); do
        if curl -fsSG --max-time 3 --data-urlencode "query=$query" "$prom/api/v1/query" 2>/dev/null | \
            jq -e '.status == "success" and (.data.result | length) == 1' >/dev/null; then return; fi
        sleep 2
    done
    echo "Timed out waiting for Prometheus: $query" >&2
    return 1
}
role='job="alfa-role",instance="api-client:8080"'
await_query "up{$role} == 1"
"${dc[@]}" stop api-client
await_query "ALERTS{alertname=\"ApiDown\",alertstate=\"firing\",$role} == 1"
"${dc[@]}" start api-client
await_query "up{$role} == 1 unless on(instance) ALERTS{alertname=\"ApiDown\",alertstate=\"firing\"}"
echo "ApiDown fired and cleared for api-client"

count_sql='SELECT count(*) FROM "__EFMigrationsHistory"'
clean_count=$(sql alfa -c "$count_sql")
"${dc[@]}" --profile obs stop prometheus api api-client api-agent api-bank worker jobs
sql postgres -c 'ALTER DATABASE alfa RENAME TO ops_clean'
sql postgres -c 'CREATE DATABASE alfa'
export ConnectionStrings__Postgres="Host=postgres;Database=alfa;Username=alfa;Password=$RELEASE_DB_PASSWORD"
docker run --rm --network "${project}_data" -e ConnectionStrings__Postgres -e Demo__Seed=false \
    "$project-previous" --migrate >/dev/null
old_count=$(sql alfa -c "$count_sql")
test "$old_count" -gt 0
test "$old_count" -lt "$clean_count"
"${old[@]}" up -d --no-deps --no-build --force-recreate mock-external
"${old[@]}" up -d --no-deps --no-build --force-recreate gateway-integration
"${old[@]}" up -d --no-deps --no-build --wait --wait-timeout 120 api-client api-agent api-bank
inn=980000000101
clone=$(printf '{"inn":"%s","template":"coffee"}' "$inn")
"${old[@]}" exec -T gateway-integration wget -qO- --header='Content-Type: application/json' \
    --post-data="$clone" http://127.0.0.1:8080/admin/companies | jq -e --arg inn "$inn" '.inn == $inn' >/dev/null
create_application
"${old[@]}" up -d --no-deps --no-build --wait --wait-timeout 120 worker
issue_and_repay
read_fixture > "$tmp/before-upgrade"

"${old[@]}" stop api-client api-agent api-bank worker
"${dc[@]}" run --rm --no-deps migrator >/dev/null
test "$(sql alfa -c "$count_sql")" = "$clean_count"
"${dc[@]}" up -d --no-build --no-deps --force-recreate mock-external
"${dc[@]}" up -d --no-build --no-deps --force-recreate gateway-integration
"${dc[@]}" up -d --no-build --no-deps --wait --wait-timeout 180 api api-client api-agent api-bank worker jobs
read_fixture > "$tmp/after-upgrade"
cmp "$tmp/before-upgrade" "$tmp/after-upgrade"
echo "Upgraded application, attached document and loan balance verified ($old_count to $clean_count migrations)"

"${dc[@]}" --profile obs stop
COMPOSE_PROJECT_NAME="$project" bash deploy/backup/snapshot.sh "$tmp/copy"
"${dc[@]}" --profile obs down --rmi local
bash deploy/backup/restore.sh "$tmp/copy" "$restored"
"${dr[@]}" up --build -d --wait --wait-timeout 300
check_gateways dr
read_fixture > "$tmp/after-restore"
cmp "$tmp/before-upgrade" "$tmp/after-restore"
echo "Restored application, document bytes and outstanding loan balance verified over HTTPS"
cat "$tmp/after-restore"
