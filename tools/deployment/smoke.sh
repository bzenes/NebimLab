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
    docker compose --file compose.yaml --project-name "$project" --profile migration "$@"
}

verify_sql_container() {
    local container_id owner mount volume
    container_id="$(compose ps -q sql)" && [[ -n "$container_id" ]] || return 1
    owner="$(docker inspect --format '{{ index .Config.Labels "com.docker.compose.project" }}' "$container_id")" || return 1
    mount="$(docker inspect --format '{{range .Mounts}}{{if eq .Destination "/var/opt/mssql"}}{{.Type}}:{{.Name}}{{end}}{{end}}' "$container_id")" || return 1
    [[ "$owner" == "$project" && "$mount" == "volume:${project}_sql-data" ]] || return 1
    for volume in sql-data rabbit-data; do
        owner="$(docker volume inspect --format '{{ index .Labels "com.docker.compose.project" }}' "${project}_${volume}")" || return 1
        [[ "$owner" == "$project" ]] || return 1
    done
}

smoke_sql() {
    compose exec -T sql /bin/bash -ec '
        export SQLCMDPASSWORD="$(cat /run/secrets/sql_admin_password)"
        exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -I -b -l 5 -t 10 -d "$1"
    ' nebimlab-smoke "$1"
}

verify_test_database() {
    verify_sql_container || return 1
    smoke_sql NebimLabCompose <<SQL
IF DB_NAME() <> N'NebimLabCompose' THROW 51000, 'Unexpected smoke database.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.extended_properties
    WHERE class = 0 AND name = N'NebimLabSmokeOwner' AND CONVERT(nvarchar(128), value) = N'$project')
    THROW 51001, 'Smoke database ownership could not be verified.', 1;
SQL
}

run_migration() {
    verify_test_database
    [[ "$(cat "$NEBIMLAB_SECRETS_DIR/sql_admin_connection")" == "$admin_connection" ]]
    compose run --rm --no-deps migrate
}

cleanup() {
    local result=$?
    if (( result != 0 )); then
        compose logs --tail 100 >&2 || true
    fi
    if ! verify_test_database || ! compose down --volumes; then
        printf 'Smoke cleanup stopped. Database ownership or cleanup could not be confirmed for %s.\n' "$project" >&2
        exit 1
    fi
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
admin_connection="Server=sql;Database=NebimLabCompose;User ID=sa;Password=${sql_admin_password};Encrypt=True;TrustServerCertificate=True"
printf '%s' "$admin_connection" > "$NEBIMLAB_SECRETS_DIR/sql_admin_connection"
printf 'Server=sql;Database=NebimLabCompose;User ID=nebimlab_runtime;Password=%s;Encrypt=True;TrustServerCertificate=True' \
    "$sql_runtime_password" > "$NEBIMLAB_SECRETS_DIR/sql_runtime_connection"
printf '%s' "$rabbit_password" > "$NEBIMLAB_SECRETS_DIR/rabbit_password"
printf 'amqp://nebimlab_runtime:%s@rabbit:5672/' "$rabbit_password" > "$NEBIMLAB_SECRETS_DIR/rabbit_connection"
chmod 0444 "$NEBIMLAB_SECRETS_DIR"/*

compose build --pull api worker migrate
compose up -d --wait --wait-timeout 180 sql rabbit redis
verify_sql_container
smoke_sql tempdb <<'SQL'
IF DB_NAME() <> N'tempdb' THROW 51000, 'Unexpected bootstrap database.', 1;
IF DB_ID(N'NebimLabCompose') IS NOT NULL THROW 51001, 'A smoke database already exists.', 1;
EXEC(N'CREATE DATABASE [NebimLabCompose]');
SQL
smoke_sql NebimLabCompose <<SQL
IF DB_NAME() <> N'NebimLabCompose' THROW 51000, 'Unexpected smoke database.', 1;
EXEC sys.sp_addextendedproperty @name = N'NebimLabSmokeOwner', @value = N'$project';
SQL
run_migration
run_migration
verify_test_database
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
