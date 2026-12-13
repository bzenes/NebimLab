#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/../.."
project="nebimlab-smoke-$(openssl rand -hex 6)"
export NEBIMLAB_SECRETS_DIR
NEBIMLAB_SECRETS_DIR="$(mktemp -d)"
export NEBIMLAB_API_IMAGE="${project}-api:smoke"
export NEBIMLAB_WORKER_IMAGE="${project}-worker:smoke"
export NEBIMLAB_MIGRATOR_IMAGE="${project}-migrator:smoke"

compose() {
    docker compose --project-name "$project" --profile migration "$@"
}

cleanup() {
    local result=$?
    if (( result != 0 )); then
        compose logs --tail 100 >&2 || true
    fi
    compose down --volumes --remove-orphans || true
    for secret in sql_admin_password sql_runtime_password sql_admin_connection sql_runtime_connection rabbit_password rabbit_connection; do
        rm -f -- "$NEBIMLAB_SECRETS_DIR/$secret"
    done
    rmdir -- "$NEBIMLAB_SECRETS_DIR"
}
trap cleanup EXIT

sql_admin_password="Aa1-$(openssl rand -hex 20)"
sql_runtime_password="Aa1-$(openssl rand -hex 20)"
rabbit_password="$(openssl rand -hex 20)"
printf '%s' "$sql_admin_password" > "$NEBIMLAB_SECRETS_DIR/sql_admin_password"
printf '%s' "$sql_runtime_password" > "$NEBIMLAB_SECRETS_DIR/sql_runtime_password"
printf 'Server=sql;Database=NebimLabCompose;User ID=sa;Password=%s;Encrypt=True;TrustServerCertificate=True' \
    "$sql_admin_password" > "$NEBIMLAB_SECRETS_DIR/sql_admin_connection"
printf 'Server=sql;Database=NebimLabCompose;User ID=nebimlab_runtime;Password=%s;Encrypt=True;TrustServerCertificate=True' \
    "$sql_runtime_password" > "$NEBIMLAB_SECRETS_DIR/sql_runtime_connection"
printf '%s' "$rabbit_password" > "$NEBIMLAB_SECRETS_DIR/rabbit_password"
printf 'amqp://nebimlab_runtime:%s@rabbit:5672/' "$rabbit_password" > "$NEBIMLAB_SECRETS_DIR/rabbit_connection"
chmod 0444 "$NEBIMLAB_SECRETS_DIR"/*

compose build --pull api worker migrate
compose up -d --wait --wait-timeout 180 sql rabbit redis
compose run --rm --no-deps migrate
compose run --rm --no-deps migrate
compose exec -T sql /bin/bash -ec '
    export SQLCMDPASSWORD="$(cat /run/secrets/sql_admin_password)"
    NebimLabRuntimePassword="$(cat /run/secrets/sql_runtime_password)"
    case "$NebimLabRuntimePassword" in
        ""|*[!a-zA-Z0-9-]*) exit 1 ;;
    esac
    export NebimLabRuntimePassword
    exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -I -b -d NebimLabCompose
' < tools/deployment/grant-runtime.sql
compose up -d api worker

api="http://$(compose port api 8080)"
worker="http://$(compose port worker 8080)"

wait_for_status() {
    local url="$1" expected="$2" status
    for ((attempt=0; attempt<45; attempt++)); do
        status="$(curl --silent --output /dev/null --max-time 5 --write-out '%{http_code}' "$url" || true)"
        if [[ "$status" == "$expected" ]]; then
            return 0
        fi
        sleep 2
    done
    printf 'Expected HTTP %s at %s, received %s\n' "$expected" "$url" "$status" >&2
    return 1
}

wait_for_status "$api/health/live" 200
wait_for_status "$worker/health/live" 200
wait_for_status "$api/health/ready" 200
wait_for_status "$worker/health/ready" 200
wait_for_status "$api/api/products" 401
wait_for_status "$worker/api/products" 404
test "$(compose exec -T api id -u)" -ne 0
test "$(compose exec -T worker id -u)" -ne 0
python3 tools/deployment/load.py "$api/health/ready"

compose stop sql
wait_for_status "$api/health/ready" 503
wait_for_status "$api/health/live" 200
compose up -d --wait --wait-timeout 180 sql
wait_for_status "$api/health/ready" 200
wait_for_status "$worker/health/ready" 200
