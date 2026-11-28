# Sourced by verify.sh after it starts a disposable PostgreSQL and encrypted S3.
drill_sql() {
    local instance=$1
    shift
    docker exec -i "$instance-pg" psql -X -qAt -v ON_ERROR_STOP=1 -U postgres "$@"
}

drill_migrator() {
    local container_args=()
    if [[ -n ${copy_container:-} ]]; then container_args+=(--name "$copy_container"); fi
    docker run --rm "${container_args[@]}" --network "$project-net" --memory=512m --cpus=1 \
        -e "ConnectionStrings__Postgres=Host=$project-pg;Database=postgres;Username=postgres;Password=$salt" \
        -e Demo__Seed=false -e Documents__Store=s3 -e "Documents__ServiceUrl=http://$project-s3:8333" \
        -e Documents__AccessKey=verify -e "Documents__SecretKey=$salt" \
        "${J10_API_IMAGE:?Set J10_API_IMAGE to the locally built application image}" "$@"
}

drill_snapshot() {
    local stage=$1
    local db_bytes dump_bytes
    drill_sql "$project" -c 'VACUUM FULL document_contents'
    db_bytes=$(drill_sql "$project" -c 'SELECT pg_database_size(current_database())')
    dump_bytes=$(docker exec "$project-pg" pg_dump -U postgres -Fc postgres | wc -c)
    docker stop -t 45 "$project-pg" "$project-s3" >/dev/null
    COMPOSE_PROJECT_NAME="$project" bash snapshot.sh "$root/$stage"
    local pg_bytes s3_bytes
    pg_bytes=$(stat -c %s "$root/$stage/pgdata.tar.gz")
    s3_bytes=$(stat -c %s "$root/$stage/storage.tar.gz")
    printf 'stage=%s db_bytes=%d pg_dump_bytes=%d pg_volume_backup_bytes=%d storage_volume_backup_bytes=%d full_backup_bytes=%d\n' \
        "$stage" "$db_bytes" "$dump_bytes" "$pg_bytes" "$s3_bytes" "$((pg_bytes+s3_bytes))"
}

verify_documents() {
    drill_migrator --migrate > "$root/init.log" || { tail -10 "$root/init.log"; return 1; }
    s3 -X PUT "$endpoint/documents" >/dev/null
    drill_sql "$project" <<'SQL'
CREATE EXTENSION IF NOT EXISTS pgcrypto;
WITH payload AS (
    SELECT (n-1)/100 AS file_no, string_agg(gen_random_bytes(1024), ''::bytea ORDER BY n) AS content
    FROM generate_series(1,100000) AS n GROUP BY (n-1)/100
)
INSERT INTO document_contents ("Id","ApplicationId","Content","Sha256","StoredAt")
SELECT gen_random_uuid(), gen_random_uuid(), content, encode(digest(content,'sha256'),'hex'), now() FROM payload;
INSERT INTO document_objects ("Id","ApplicationId","Sha256","SizeBytes","ContentType","StoredAt")
SELECT "Id","ApplicationId","Sha256",octet_length("Content"),'application/octet-stream',"StoredAt" FROM document_contents;
SQL
    local manifest='SELECT "Id", "ApplicationId", "Sha256", "SizeBytes" FROM document_objects ORDER BY "Id"'
    drill_sql "$project" -F '|' -c "$manifest" > "$root/manifest"
    test "$(wc -l < "$root/manifest")" -eq 1000
    drill_snapshot before
    docker start "$project-pg" "$project-s3" >/dev/null
    ready "$project"
    # Interrupt only our disposable migrator after its first committed batch.
    local copied=0 first_pid copy_name="$project-copy"
    copy_container="$copy_name" drill_migrator --migrate-documents > "$root/first-copy.log" 2>&1 &
    first_pid=$!
    while kill -0 "$first_pid" 2>/dev/null; do
        copied=$(drill_sql "$project" -c 'SELECT count(*) FROM document_objects WHERE "Key" IS NOT NULL')
        if (( copied > 0 )); then break; fi
        sleep 0.1
    done
    test "$copied" -gt 0 && test "$copied" -lt 1000
    docker kill "$copy_name" >/dev/null
    if wait "$first_pid"; then echo "Expected the migration to be interrupted" >&2; return 1; fi
    copied=$(drill_sql "$project" -c 'SELECT count(*) FROM document_objects WHERE "Key" IS NOT NULL')
    test "$copied" -gt 0 && test "$copied" -lt 1000
    local resumed
    resumed=$(drill_migrator --migrate-documents)
    printf '%s\n' "$resumed" | tail -1
    grep -Fq "Скопировано $((1000-copied)), сверено 1000, удалено из БД 0" <<< "$resumed"
    printf 'interrupted_after_committed=%d resumed_remaining=%d\n' "$copied" "$((1000-copied))"
    drill_migrator --migrate-documents --delete
    test "$(drill_sql "$project" -c 'SELECT count(*) FROM document_contents')" = 0
    drill_snapshot after
    local start_restore=$SECONDS
    bash restore.sh "$root/after" "$recovered"
    start "$recovered"
    drill_sql "$recovered" -F '|' -c "$manifest" | cmp - "$root/manifest"
    drill_sql "$recovered" -F '|' -c 'SELECT "Key","Sha256","SizeBytes" FROM document_objects ORDER BY "Id"' > "$root/objects"
    local key expected size checked=0
    while IFS='|' read -r key expected size; do
        s3 "$endpoint/documents/$key" -o "$root/object"
        test "$(wc -c < "$root/object")" -eq "$size"
        test "$(sha256sum "$root/object" | cut -d' ' -f1)" = "$expected"
        checked=$((checked+1))
    done < "$root/objects"
    test "$checked" -eq 1000
    printf 'restored_files=%d verified_bytes=%d restore_and_verify_seconds=%d encryption=enabled\n' "$checked" "$((checked*102400))" "$((SECONDS-start_restore))"
}
