#!/usr/bin/env bash
# Согласованная физическая копия остановленных PostgreSQL и SeaweedFS.
set -euo pipefail
umask 077
: "${COMPOSE_PROJECT_NAME:?Укажите имя исходного проекта Compose}"
dest=${1:?Укажите новый каталог копии}
image=postgres:17.11-alpine

volume_for() {
    local service=$1 path=$2 id volume
    id=$(docker ps -aq --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME" \
        --filter "label=com.docker.compose.service=$service")
    [[ -n "$id" && "$id" != *$'\n'* ]] || { echo "Ожидался один контейнер $service" >&2; return 1; }
    volume=$(docker inspect --format "{{range .Mounts}}{{if and (eq .Type \"volume\") (eq .Destination \"$path\")}}{{.Name}}{{end}}{{end}}" "$id")
    [[ -n "$volume" ]] || { echo "Том $service не найден" >&2; return 1; }
    [[ -z "$(docker ps -q --filter "volume=$volume")" ]] || { echo "Том $volume занят. Остановите сервисы на время копирования." >&2; return 1; }
    printf '%s\n' "$volume"
}

pg=$(volume_for postgres /var/lib/postgresql/data)
objects=$(volume_for storage /data)
docker run --rm --pull=never --network none -e LC_ALL=C \
    --mount "type=volume,src=$pg,dst=/source,readonly" --entrypoint sh "$image" \
    -ec 'test "$(cat /source/PG_VERSION)" = 17 && pg_controldata /source | grep -Eq "^Database cluster state: +shut down$"'

# mkdir резервирует имя. В незавершённой копии нет контрольного файла SHA256SUMS.
mkdir -- "$dest"
for component in pgdata storage; do
    volume=$pg
    if [[ $component == storage ]]; then volume=$objects; fi
    docker run --rm --pull=never --network none --mount "type=volume,src=$volume,dst=/source,readonly" \
        --entrypoint tar "$image" -C /source -cf - . | gzip -1 > "$dest/$component.tar.gz"
done
(
    cd -- "$dest"
    sha256sum pgdata.tar.gz storage.tar.gz > checksums.tmp
    mv checksums.tmp SHA256SUMS
)
printf 'Снимок готов за %s с. Каталог: %s\n' "$SECONDS" "$dest"
