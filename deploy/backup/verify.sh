#!/usr/bin/env bash
set -euo pipefail
umask 077
cd -- "$(dirname -- "$0")"
if [[ $# -ne 0 && ( $# -ne 1 || $1 != --1000-documents ) ]]; then echo "Usage: verify.sh [--1000-documents]" >&2; exit 2; fi
root=$(mktemp -d)
t=$(basename "$root" | tr '[:upper:].' '[:lower:]-')
project=alfa-drill-$t
recovered=alfa-recovered-$t
pg=postgres:17.11-alpine
sw=chrislusf/seaweedfs:3.97
salt=$(openssl rand -hex 16)
cfg="$root/s3.json"
printf '{"identities":[{"name":"verify","credentials":[{"accessKey":"verify","secretKey":"%s"}],"actions":["Admin","Read","List","Write","Tagging"]}]}' "$salt" > "$cfg"
cleanup() {
    for p in "$project" "$recovered"; do
        for c in pg s3; do docker rm -f "$p-$c" >/dev/null 2>&1 || true; done
        for v in pgdata storage; do docker volume rm "${p}_$v" >/dev/null 2>&1 || true; done
    done
    docker network rm "$project-net" >/dev/null 2>&1 || true
    rm -rf -- "$root"
}
trap cleanup EXIT
docker network create "$project-net" >/dev/null
start() {
    local p=$1
    docker run -d --network "$project-net" --name "$p-pg" --label "com.docker.compose.project=$p" --label com.docker.compose.service=postgres \
        -e POSTGRES_PASSWORD="$salt" --mount "type=volume,src=${p}_pgdata,dst=/var/lib/postgresql/data" "$pg" >/dev/null
    docker run -d --network "$project-net" --name "$p-s3" --label "com.docker.compose.project=$p" --label com.docker.compose.service=storage \
        -p 127.0.0.1::8333 --mount "type=volume,src=${p}_storage,dst=/data" --mount "type=bind,src=$cfg,dst=/etc/seaweedfs/s3.json,readonly" \
        "$sw" server -dir=/data -s3 -s3.config=/etc/seaweedfs/s3.json -filer.encryptVolumeData -volume.max=10 -master.volumeSizeLimitMB=32 >/dev/null
    ready "$p"
}
ready() {
    local p=$1
    endpoint=http://$(docker port "$p-s3" 8333/tcp)
    for n in $(seq 1 80); do if docker exec "$p-pg" pg_isready -U postgres >/dev/null && s3 "$endpoint/" >/dev/null 2>&1; then return; fi; sleep 1; done
    echo "Сервисы не готовы"; return 1
}
s3() { curl -fsS --max-time 10 --user "verify:$salt" --aws-sigv4 'aws:amz:us-east-1:s3' "$@"; }
start "$project"
if [[ ${1:-} == --1000-documents ]]; then
    source ./document-drill.sh
    verify_documents
    exit
fi
printf 'Файл для приёмки J10\n' > "$root/document"
sha=$(sha256sum "$root/document" | cut -d' ' -f1)
s3 -X PUT "$endpoint/documents" >/dev/null
s3 -T "$root/document" -H "x-amz-meta-sha256: $sha" -H 'Content-Type: text/plain' "$endpoint/documents/fixture" >/dev/null
s3 -T "$root/document" "$endpoint/documents/other" >/dev/null
docker exec "$project-pg" psql -U postgres -v ON_ERROR_STOP=1 -qc "create table document_objects (key text primary key, sha256 text, size_bytes int, content_type text); insert into document_objects values ('fixture','$sha',$(wc -c < "$root/document"),'text/plain')"
if COMPOSE_PROJECT_NAME="$project" bash snapshot.sh "$root/forbidden" >/dev/null 2>&1; then echo "Снимок открытой БД разрешён"; exit 1; fi
docker stop -t 45 "$project-pg" "$project-s3" >/dev/null
COMPOSE_PROJECT_NAME="$project" bash snapshot.sh "$root/copy"
start_restore=$SECONDS
bash restore.sh "$root/copy" "$recovered"
if bash restore.sh "$root/copy" "$recovered" >/dev/null 2>&1; then echo "Повторная запись разрешена"; exit 1; fi
start "$recovered"
row=$(docker exec "$recovered-pg" psql -U postgres -Atc "select sha256 || '|' || size_bytes || '|' || content_type from document_objects where key='fixture'")
s3 "$endpoint/documents/fixture" -D "$root/headers" -o "$root/restored"
cmp "$root/document" "$root/restored"
s3 "$endpoint/documents/other" | cmp "$root/document" -
grep -iq "^x-amz-meta-sha256: $sha" "$root/headers"
grep -iq "^Content-Type: text/plain" "$root/headers"
test "$row" = "$sha|$(wc -c < "$root/restored")|text/plain"
printf 'Восстановлены строка PostgreSQL, документ, метаданные S3 и независимый объект. RTO %s с; SHA-256 %s.\n' "$((SECONDS-start_restore))" "$sha"
