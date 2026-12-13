#!/bin/sh
set -eu

cd -- "$(dirname -- "$0")/.."
if ! command -v docker >/dev/null 2>&1 || ! docker compose version >/dev/null 2>&1; then
    echo "Docker and Docker Compose are required." >&2
    exit 1
fi

if [ ! -e .env ]; then
    cp .env.example .env
    sed -i "s/^ANALYSEDOCS_UID=.*/ANALYSEDOCS_UID=$(id -u)/; s/^ANALYSEDOCS_GID=.*/ANALYSEDOCS_GID=$(id -g)/" .env
    mkdir -p "$HOME/AnalyseDocs/Eingang/Dokumente" "$HOME/AnalyseDocs/Archiv/Dokumente" \
        "$HOME/AnalyseDocs/Eingang/Fotos_und_Videos" "$HOME/AnalyseDocs/Archiv/Fotos_und_Videos" \
        "$HOME/.local/share/AnalyseDocs"
    echo "Created .env and default directories. Edit .env to change paths or port."
else
    echo "Using existing .env; configured directories must already exist."
fi

docker compose up -d --build
echo "AnalyseDocs started. Open the configured local address (default: http://127.0.0.1:5185)."
echo "Document analysis requires Ollama on the host; see README.de.md."
