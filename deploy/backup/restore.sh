#!/usr/bin/env bash
# Восстанавливает данные в новые тома Compose. Рабочие сервисы не переключаются.
set -euo pipefail
umask 077
dest=${1:?Укажите каталог копии}
project=${2:?Укажите новое имя проекта}
[[ "$project" =~ ^[a-z0-9][a-z0-9_-]*$ ]] || { echo 'Недопустимое имя проекта' >&2; exit 1; }
image=postgres:17.11-alpine
owner=$(cat /proc/sys/kernel/random/uuid)
cd -- "$dest"
# Имена фиксированы, даже если в каталог попал чужой файл с перечнем хешей.
sha256sum pgdata.tar.gz storage.tar.gz | cmp -s - SHA256SUMS || { echo 'Копия не прошла проверку SHA-256' >&2; exit 1; }
[[ -z "$(docker ps -aq --filter "label=com.docker.compose.project=$project")" ]] || { echo 'Проект уже существует' >&2; exit 1; }
for component in pgdata storage; do
    if docker volume inspect "${project}_$component" >/dev/null 2>&1; then echo 'Целевой том уже существует' >&2; exit 1; fi
done
for component in pgdata storage; do
    vol="${project}_$component"
    docker volume create --label "com.docker.compose.project=$project" \
        --label "com.docker.compose.volume=$component" --label "alfa.restore=$owner" "$vol" >/dev/null
    # Docker возвращает и уже существующий том при одновременном запуске.
    [[ "$(docker volume inspect -f '{{index .Labels "alfa.restore"}}' "$vol")" == "$owner" ]] || { echo 'Имя тома занято другим восстановлением' >&2; exit 1; }
    gzip -dc "$component.tar.gz" | docker run --rm -i --pull=never --network none \
        --mount "type=volume,src=$vol,dst=/restore" --entrypoint tar "$image" -C /restore -xpf -
done
printf 'Два тома проекта %s восстановлены за %s с.\n' "$project" "$SECONDS"
