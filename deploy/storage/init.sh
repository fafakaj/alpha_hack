#!/bin/sh
# Создаёт бакет documents. Повтор ничего не меняет. Ждём, пока filer зарегистрируется у master: сразу после старта его ещё нет.
i=0
while [ "$i" -lt 30 ]; do
  if printf 's3.bucket.create -name documents\ns3.bucket.list\n' | weed shell -master=storage:9333 2>&1 | grep -q 'documents.*size'; then
    echo 'бакет documents готов'
    exit 0
  fi
  i=$((i + 1))
  sleep 2
done
echo 'бакет documents не создан'
exit 1
