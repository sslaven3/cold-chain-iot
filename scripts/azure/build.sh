#!/usr/bin/env sh
# Builds the six images with the local Docker (Docker Desktop must be running) and pushes
# them to the Azure Container Registry, tagged with the git commit:
#
#   cargo-api, cargo-ingest, cargo-processor  cloud/Dockerfile (+ the contracts build context)
#   web                                       web/Dockerfile, with scripts/azure/nginx.conf
#   truck-sim                                 sim/Dockerfile
#   migrate                                   db/ in a psql image (runs db/migrate.sh)
#
# Why locally: free-account subscriptions can't run ACR Tasks, so `az acr build` fails
# with TasksOperationsNotAllowed. `az acr login` gives Docker a short-lived Azure token,
# so no registry password is involved. The repo's Dockerfiles and the VPS build are
# unchanged; only the web image gets a different nginx config (staged in out/build).
set -eu
. "$(dirname "$0")/lib.sh"
require_login
docker info >/dev/null 2>&1 || { echo "Start Docker Desktop first." >&2; exit 1; }
TAG=$NEW_TAG
REG="$ACR.azurecr.io"

STAGE="$OUT/build"
rm -rf "$STAGE"
mkdir -p "$STAGE/web" "$STAGE/db"

# web: the dashboard with the Azure nginx config.
(cd "$REPO/web" && tar --exclude='node_modules' --exclude='dist' -cf - .) | (cd "$STAGE/web" && tar -xf -)
cp "$AZ_DIR/nginx.conf" "$STAGE/web/nginx.conf"

# migrate: db/ (migrations, seed, migrate.sh) in an image with psql.
cp -r "$REPO/db/." "$STAGE/db/"
cat > "$STAGE/db/Dockerfile" <<'EOF'
FROM postgres:16-alpine
COPY . /db/
ENTRYPOINT ["sh", "/db/migrate.sh"]
EOF

build() { # image [docker build args...] context
  image=$1; shift
  log="$OUT/build-$image.log"
  say "Building $image:$TAG (log: out/build-$image.log)"
  if ! docker build --platform linux/amd64 -t "$REG/$image:$TAG" -t "$REG/$image:latest" "$@" \
      > "$log" 2>&1; then
    tail -n 30 "$log" >&2
    echo "Building $image failed; see $log" >&2
    exit 1
  fi
}

build cargo-api --build-arg PROJECT=Cargo.Api --build-context "contracts=$REPO/contracts" "$REPO/cloud"
build cargo-ingest --build-arg PROJECT=Cargo.Ingest --build-context "contracts=$REPO/contracts" "$REPO/cloud"
build cargo-processor --build-arg PROJECT=Cargo.Processor --build-context "contracts=$REPO/contracts" "$REPO/cloud"
build web "$STAGE/web"
build truck-sim "$REPO/sim"
build migrate "$STAGE/db"

say "Pushing to $REG"
az acr login -n "$ACR" -o none
for image in cargo-api cargo-ingest cargo-processor web truck-sim migrate; do
  docker push -q "$REG/$image:$TAG" >/dev/null
  docker push -q "$REG/$image:latest" >/dev/null
  echo "$image:$TAG"
done

BUILT_TAG=$TAG
save_state
