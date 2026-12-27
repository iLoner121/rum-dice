#!/bin/sh
set -eu
umask 077
case "${1:-run}" in
  check) ;;
  run|probe)
    if [ -f /run/secrets/qq_app_secret ]; then
      RUMDICE_QQ_APP_SECRET=$(cat /run/secrets/qq_app_secret)
      export RUMDICE_QQ_APP_SECRET
    fi
    if [ -f /run/secrets/kook_token ]; then
      RUMDICE_KOOK_TOKEN=$(cat /run/secrets/kook_token)
      export RUMDICE_KOOK_TOKEN
    fi
    ;;
  *) echo "Expected run, probe or check" >&2; exit 2 ;;
esac
exec dotnet /app/RumDice.dll "${1:-run}" --instance-dir /instance
