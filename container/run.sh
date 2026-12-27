#!/bin/sh
set -eu

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
repo=$(dirname -- "$here")
ui=${CINDER_UI_DIR:-$repo/../cinder-ui}
env_file=$here/cinder.env
choices=$here/.env
image=localhost/cinder:local
whisper_image=localhost/cinder-whisper:local

usage() {
    cat <<EOF
usage: container/run.sh [command] [options]

  start          build and start her (this is the default)
  stop           stop her, everything she remembers stays
  logs           follow her log
  status         show what's running
  update         get the newest code, rebuild and restart
  config-check   check cinder.env and say what needs fixing
  prepare        only create cinder.env and copy the files compose needs

options for start:
  --ollama       run Ollama in a container too
  --whisper      run speech to text in a container too
  --gpu          give those two the NVIDIA GPU
  --bot-only     go back to just the bot

CINDER_ENGINE=docker or CINDER_ENGINE=podman picks one if you have both.
EOF
}

die() {
    echo "$*" >&2
    exit 1
}

find_engine() {
    engine=${CINDER_ENGINE:-}
    if [ -z "$engine" ]; then
        for engine in docker podman none; do
            if command -v "$engine" >/dev/null 2>&1 && "$engine" info >/dev/null 2>&1; then break; fi
        done
    fi
    case $engine in
        docker | podman) ;;
        none)
            if command -v docker >/dev/null 2>&1; then
                die "docker is installed but not answering. Start it (sudo systemctl start docker) or add yourself to the docker group, then log in again."
            fi
            die "need docker or podman, install one of them first"
            ;;
        *) die "CINDER_ENGINE has to be docker or podman" ;;
    esac
    command -v "$engine" >/dev/null 2>&1 || die "$engine isn't installed"
}

value() {
    [ -f "$2" ] || return 0
    sed -n "s/^[[:space:]]*$1=//p" "$2" | tail -n 1 | tr -d "\"'\r"
}

put() {
    if grep -q "^#\{0,1\}$1=" "$3"; then
        sed "s|^#\{0,1\}$1=.*|$1=$2|" "$3" >"$3.new"
    else
        { cat "$3"; echo "$1=$2"; } >"$3.new"
    fi
    cat "$3.new" >"$3"
    rm -f "$3.new"
}

has() {
    case ",$profiles," in *",$1,"*) return 0 ;; esac
    return 1
}

read_choices() {
    profiles=$(value COMPOSE_PROFILES "$choices")
    gpu=$(value CINDER_GPU "$choices")
    changed=
    for arg in "$@"; do
        case $arg in
            --ollama) has ollama || profiles=${profiles:+$profiles,}ollama ;;
            --whisper) has whisper || profiles=${profiles:+$profiles,}whisper ;;
            --gpu) gpu=1 ;;
            --bot-only) profiles='' gpu='' ;;
            *) usage >&2; exit 2 ;;
        esac
        changed=1
    done
    [ -n "$changed" ] || return 0
    [ -f "$choices" ] || : >"$choices"
    put COMPOSE_PROFILES "$profiles" "$choices"
    put CINDER_GPU "$gpu" "$choices"
}

copy_assets() {
    if [ ! -f "$ui/persona.md" ]; then
        command -v git >/dev/null 2>&1 || die "her dashboard and persona live in cinder-ui, put that repo in $ui"
        branch=$(git -C "$repo" symbolic-ref -q --short HEAD 2>/dev/null || echo main)
        case $branch in dev | beta | main) ;; *) branch=main ;; esac
        echo "getting cinder-ui ($branch) into $ui"
        git clone -q --depth 1 -b "$branch" https://github.com/cinderai/cinder-ui "$ui" || die "couldn't clone cinder-ui. Put it in $ui yourself, or set CINDER_UI_DIR"
    fi
    rm -rf "$here/assets/ui" "$here/assets/services"
    mkdir -p "$here/assets/services"
    cp -r "$ui/ui" "$here/assets/ui"
    cp "$ui"/services/*.py "$here/assets/services/"
    for f in persona.md appearance.md look.txt desktop_apps.json; do
        if [ -f "$ui/$f" ]; then cp "$ui/$f" "$here/assets/$f"; fi
    done
}

make_env() {
    [ ! -e "$env_file" ] || return 0
    (umask 077 && cp "$repo/cinder.env.example" "$env_file")
    chmod 600 "$env_file"
    host=http://host.docker.internal
    ollama=$host:11434 whisper=$host:7871
    if has ollama; then ollama=http://ollama:11434; fi
    if has whisper; then whisper=http://whisper:7871; fi
    put OLLAMA_URL "$ollama" "$env_file"
    put WHISPER_URL "$whisper" "$env_file"
    put TTS_URL "$host:7872" "$env_file"
    put IMAGE_URL "$host:7870" "$env_file"
    echo "made $env_file"
}

check_addresses() {
    for pair in OLLAMA_URL:ollama WHISPER_URL:whisper TTS_URL:tts IMAGE_URL:image; do
        has "${pair#*:}" && continue
        case $(value "${pair%:*}" "$env_file") in
            *127.0.0.1* | *localhost*) echo "note: ${pair%:*} points at 127.0.0.1, inside a container that's the container itself. Use host.docker.internal for this machine" ;;
        esac
    done
}

run_bot() {
    if has ollama; then set -- -e OLLAMA_URL=http://ollama:11434 "$@"; fi
    if has whisper; then set -- -e WHISPER_URL=http://whisper:7871 "$@"; fi
    "$engine" run "$@"
}

build() {
    echo "building her image, the first time takes a few minutes"
    set -- "$@" -t "$image" -f "$here/Dockerfile"
    if [ "$engine" = podman ]; then set -- "$@" --format docker; fi
    "$engine" build "$@" "$repo"
}

check() {
    rc=0
    report=$(run_bot --rm -i --env-file "$env_file" -v cinder-config:/cinder --entrypoint sh "$image" -c 'cat >/tmp/cinder.env && echo CINDER_ROOT=/cinder >>/tmp/cinder.env && exec entrypoint.sh config check --env /tmp/cinder.env' <"$env_file" 2>&1) || rc=$?
    printf '%s\n' "$report" | sed "s|/tmp/cinder.env|$env_file|g"
    check_addresses
    return "$rc"
}

remove() {
    if "$engine" container inspect "$1" >/dev/null 2>&1; then
        "$engine" stop -t 30 "$1" >/dev/null
        "$engine" rm -f "$1" >/dev/null 2>&1 || true
    fi
}

run_companion() {
    if [ -n "$gpu" ] && [ "$engine" = podman ]; then
        set -- --device nvidia.com/gpu=all --security-opt label=disable "$@"
    elif [ -n "$gpu" ]; then
        set -- --gpus all "$@"
    fi
    "$engine" run -d --network cinder --restart unless-stopped "$@" >/dev/null
}

start_ollama() {
    remove cinder-ollama
    run_companion --name cinder-ollama --network-alias ollama -v cinder-ollama:/root/.ollama docker.io/ollama/ollama:latest
    tries=0
    until "$engine" exec cinder-ollama ollama list >/dev/null 2>&1; do
        tries=$((tries + 1))
        [ "$tries" -lt 30 ] || die "Ollama didn't come up, look at: $engine logs cinder-ollama"
        sleep 1
    done
    chat=$(value LOCAL_MODEL "$env_file")
    eyes=qwen2.5vl:3b
    if grep -q '^VISION_MODEL=' "$env_file"; then eyes=$(value VISION_MODEL "$env_file"); fi
    for model in "${chat:-qwen3:8b}" $eyes; do
        "$engine" exec cinder-ollama ollama show "$model" >/dev/null 2>&1 && continue
        echo "downloading $model, this can take a while"
        "$engine" exec cinder-ollama ollama pull "$model"
    done
}

start_whisper() {
    device=cpu
    if [ -n "$gpu" ]; then device=cuda; fi
    "$engine" build -t "$whisper_image" -f "$here/whisper.Dockerfile" --build-arg "GPU=$gpu" "$repo"
    remove cinder-whisper
    size=$(value WHISPER_MODEL "$env_file")
    run_companion --name cinder-whisper --network-alias whisper --cap-drop ALL --security-opt no-new-privileges \
        -e "WHISPER_MODEL=${size:-small}" -e "WHISPER_DEVICE=$device" -v cinder-whisper:/models "$whisper_image"
}

launch() {
    if ! check; then
        echo
        echo "fix those in $env_file, then run this again"
        exit 1
    fi
    "$engine" network inspect cinder >/dev/null 2>&1 || "$engine" network create cinder >/dev/null
    if has ollama; then start_ollama; else remove cinder-ollama; fi
    if has whisper; then start_whisper; else remove cinder-whisper; fi
    remove cinder
    port=$(value CINDER_WEB_PORT "$choices")
    set -- -d --name cinder --network cinder --init --restart unless-stopped --cap-drop ALL --security-opt no-new-privileges \
        --env-file "$env_file" -p "127.0.0.1:${port:-8088}:8088" -v cinder-config:/cinder -v cinder-data:/cinder/data
    if [ "$engine" = docker ]; then set -- "$@" --add-host host.docker.internal:host-gateway; fi
    run_bot "$@" "$image" >/dev/null
    echo "waiting for her to come online"
    tries=0
    while [ "$tries" -lt 30 ]; do
        tries=$((tries + 1))
        sleep 1
        if [ "$("$engine" inspect -f '{{.State.Running}} {{.RestartCount}}' cinder)" != "true 0" ]; then
            "$engine" logs --tail 20 cinder
            "$engine" stop cinder >/dev/null
            die "she started and fell over, the reason is above"
        fi
        if "$engine" logs cinder 2>&1 | grep -q 'cinder is up as'; then
            echo "she's online. Watch her with: sh $0 logs"
            return 0
        fi
    done
    echo "she's running but not online in Discord yet. If that doesn't change, check DISCORD_TOKEN and that Message Content and Server Members are on (discord.com/developers/applications, your app, Bot)"
    echo "her log: sh $0 logs"
}

pull_code() {
    [ -e "$1/.git" ] || { echo "$1 isn't a git checkout, leaving it as it is"; return 0; }
    git -C "$1" pull -q --ff-only || die "couldn't update $1, sort that out and run update again"
}

command=start
case ${1:-} in
    '') ;;
    -h | --help | help) usage; exit 0 ;;
    -*) ;;
    *) command=$1; shift ;;
esac
if [ "$command" != start ] && [ "$command" != prepare ] && [ $# -gt 0 ]; then usage >&2; exit 2; fi

case $command in
    start)
        find_engine
        read_choices "$@"
        make_env
        if [ -z "$(value DISCORD_TOKEN "$env_file")" ]; then
            die "fill in DISCORD_TOKEN, ALLOWED_GUILD_ID and OWNER_ID in $env_file, then run this again. docs/CONFIG.md shows where to find them"
        fi
        copy_assets
        build
        launch
        ;;
    prepare)
        read_choices "$@"
        make_env
        copy_assets
        echo "ready, fill in $env_file"
        ;;
    update)
        find_engine
        read_choices
        pull_code "$repo"
        if [ -d "$ui" ]; then pull_code "$ui"; fi
        make_env
        copy_assets
        build --pull
        if has ollama; then "$engine" pull docker.io/ollama/ollama:latest; fi
        launch
        ;;
    config-check)
        find_engine
        read_choices
        make_env
        if ! "$engine" image inspect "$image" >/dev/null 2>&1; then
            copy_assets
            build
        fi
        check
        ;;
    stop)
        find_engine
        for name in cinder cinder-whisper cinder-ollama; do remove "$name"; done
        echo "stopped"
        ;;
    logs)
        find_engine
        exec "$engine" logs -f --tail 200 cinder
        ;;
    status)
        find_engine
        exec "$engine" ps -a --filter name=cinder
        ;;
    *)
        usage >&2
        exit 2
        ;;
esac
