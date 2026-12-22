#!/bin/bash
# Runs both sample apps against the lab and checks what they did. Needs the lab to be up.
set -euo pipefail
cd "$(dirname "$0")/.."

on_files() { docker compose exec -T files bash -c "$1"; }
web() { docker compose exec -T web wget -qO- "$@"; }

docker compose --profile samples build web job
on_files 'mkdir -p /srv/data/in /srv/data/done /srv/data/exports; chmod 777 /srv/data/in /srv/data/done /srv/data/exports
  find /srv/data/in /srv/data/done -name "*.csv" -delete
  printf "Contoso,10.50\nFabrikam,20\n" > /srv/data/in/first.csv; printf "Adatum,30\n" > /srv/data/in/second.csv; chmod 666 /srv/data/in/*'

echo "== job: imports two files, then finds none"
docker compose run --rm job | grep "Imported" | sort
test -z "$(docker compose run --rm job | grep Imported || true)"
on_files 'test -z "$(ls /srv/data/in)" && ls /srv/data/done'

echo "== web: lists, creates and exports orders"
docker compose up -d --wait web
web 'http://localhost:8080/orders?customer=Contoso' | grep -q '"total":10.5'
web --post-data='' 'http://localhost:8080/orders?customer=Tailspin&total=40' | grep -q '"customer":"Tailspin"'
web --post-data='' 'http://localhost:8080/orders/export'
on_files 'grep -q "Tailspin,40" /srv/data/exports/orders.csv'

docker compose rm -sf web >/dev/null
echo "All sample checks passed."
