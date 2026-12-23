#!/bin/bash
# run.sh [-r relay delay in ms] [-d "docker run options"] <share> <scenario> [amount]: runs one scenario of Program.cs in the lab.
# First, in lab/: docker compose -f compose.yaml -f bench/compose.yaml up -d --build --wait files
#        and:    dotnet publish bench -c Release -o "$BENCH"
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
options=() delay=
while getopts r:d: option; do
  case $option in
    r) delay=$OPTARG ;;
    d) read -ra options <<< "$OPTARG" ;;
    *) exit 2 ;;
  esac
done
shift $((OPTIND - 1))
image=${IMAGE:-mcr.microsoft.com/dotnet/runtime:10.0-alpine}
common=(--network domainlogon-lab_corp -v "$here/../resolv.conf:/etc/resolv.conf:ro" -v "${BENCH:?folder with the published tool}:/app:ro" --tmpfs /tmp:size=4g)
if [ -n "$delay" ]; then
  docker run -d --rm --name domainlogon-bench-relay --ip 10.89.77.60 "${common[@]}" "$image" dotnet /app/bench.dll relay 10.89.77.20 "$delay" > /dev/null
  trap 'docker stop -t 1 domainlogon-bench-relay > /dev/null' EXIT
  until docker logs domainlogon-bench-relay 2>&1 | grep -q ready; do sleep 0.2; done
  options+=(--add-host files1.corp.test:10.89.77.60)
fi
docker run --rm "${common[@]}" "${options[@]}" "$image" dotnet /app/bench.dll "\\\\files1.corp.test\\$1" "${@:2}"
