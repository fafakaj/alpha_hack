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
export COMPOSE_PROFILES="" WEB_BIND=127.0.0.1 BANK_BIND=127.0.0.1 WEB_PORT=0 BANK_PORT=0 API_PORT=0
octet=$((RANDOM % 250 + 1))
export COMPOSE_SUBNET="10.200.$octet.0/24" WEB_PROXY_IP="10.200.$octet.250"
export BANK_SUBNET="10.201.$octet.0/24" BANK_PROXY_IP="10.201.$octet.250" BANK_LOCAL_CIDR="10.201.$octet.1/32"
cat > "$tmp/drill.yml" <<'YAML'
services:
  storage:
    ports: ["127.0.0.1::8333"]
  prometheus:
    ports: ["127.0.0.1::9090"]
YAML
compose=(docker compose --env-file "$private_env" -f docker-compose.yml -f deploy/compose.release.yml -f "$tmp/drill.yml")
dc=("${compose[@]}" -p "$project")
dr=("${compose[@]}" -p "$restored")
cleanup() {
    "${dr[@]}" down -v >/dev/null
    "${dc[@]}" --profile obs down -v --rmi local >/dev/null
    docker image rm "$project-previous" >/dev/null 2>&1 || true
    rm -rf -- "$tmp"
}
trap cleanup EXIT

# An older application creates a real schema one migration behind the current release.
git archive "$previous" backend seed | docker build --target api -f backend/Dockerfile -t "$project-previous" - >/dev/null
"${dc[@]}" up --build -d --wait --wait-timeout 300
sql() { "${dc[@]}" exec -T postgres psql -XqAt -v ON_ERROR_STOP=1 -U alfa -d "$1" "${@:2}"; }
public=http://$("${dc[@]}" port gateway-public 8080)
bank=http://$("${dc[@]}" port gateway-bank 8080)
test "$(sql alfa -c 'SELECT count(*) FROM loan_applications')" = 0
curl -fsS "$public/api/v1/companies" | jq -e '. == []' >/dev/null
test "$(curl -sS -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    -d '{"login":"analyst","password":"alfa-demo"}' "$bank/api/v1/backoffice/login")" = 401
token=$(printf '{"login":"analyst","password":"%s"}' "$RELEASE_ANALYST_PASSWORD" | \
    curl -fsS --json @- "$bank/api/v1/backoffice/login" | jq -er .accessToken)
test "$(curl -sS -o /dev/null -w '%{http_code}' -X POST -H "Authorization: Bearer $token" \
    "$bank/api/v1/demo/reset")" = 404
echo "Clean install and disabled demo verified"

sql alfa -c 'CREATE DATABASE ops_upgrade'
export ConnectionStrings__Postgres="Host=postgres;Database=ops_upgrade;Username=alfa;Password=$RELEASE_DB_PASSWORD"
docker run --rm --network "${project}_data" -e ConnectionStrings__Postgres -e Demo__Seed=false \
    "$project-previous" --migrate >/dev/null
count_sql='SELECT count(*) FROM "__EFMigrationsHistory"'
old_count=$(sql ops_upgrade -c "$count_sql")
test "$old_count" -gt 0
printf 'Persistent release fixture\n' > "$tmp/document"
digest=$(sha256sum "$tmp/document" | cut -d' ' -f1)
s3() { curl --fail --silent --show-error --max-time 20 --aws-sigv4 aws:amz:us-east-1:s3 --user "$STORAGE_ACCESS_KEY:$STORAGE_SECRET_KEY" "$@"; }
s3 -T "$tmp/document" "http://$("${dc[@]}" port storage 8333)/documents/release-probe"
sql ops_upgrade -v sha="$digest" -v size="$(wc -c < "$tmp/document")" <<'SQL'
INSERT INTO document_objects ("Id","ApplicationId","Key","Sha256","SizeBytes","ContentType","StoredAt")
VALUES (gen_random_uuid(),gen_random_uuid(),'release-probe',:'sha',:size,'text/plain',now());
SQL
"${dc[@]}" run --rm --no-deps -e ConnectionStrings__Postgres migrator >/dev/null
new_count=$(sql ops_upgrade -c "$count_sql")
test "$new_count" -gt "$old_count"
test "$new_count" = "$(sql alfa -c "$count_sql")"
metadata="SELECT \"Sha256\" FROM document_objects WHERE \"Key\" = 'release-probe'"
test "$(sql ops_upgrade -c "$metadata")" = "$digest"
echo "Upgrade from $previous verified ($old_count to $new_count migrations)"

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

"${dc[@]}" --profile obs stop
COMPOSE_PROJECT_NAME="$project" bash deploy/backup/snapshot.sh "$tmp/copy"
"${dc[@]}" --profile obs down --rmi local
bash deploy/backup/restore.sh "$tmp/copy" "$restored"
"${dr[@]}" up -d --wait --wait-timeout 120 postgres storage
test "$("${dr[@]}" exec -T postgres psql -XqAt -U alfa -d ops_upgrade -c "$metadata")" = "$digest"
url="http://$("${dr[@]}" port storage 8333)/documents/release-probe"
s3 --retry 15 --retry-all-errors --retry-delay 1 "$url" -o "$tmp/restored"
cmp "$tmp/document" "$tmp/restored"
echo "Restored PostgreSQL metadata and S3 bytes verified"
