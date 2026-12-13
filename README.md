# AnalyseDocs

[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED)](https://docs.docker.com/compose/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

**English** | [Deutsch – ausführliche Anleitung](README.de.md)

AnalyseDocs is a self-hosted tool for reviewing and organizing documents, photos, and videos.
It uses a locally configured Ollama vision model to suggest document dates, titles, and categories,
then creates a plan for review before copying or moving documents into an archive.
The German-language web interface also sorts media by date and provides a browsable photo and video gallery.

**Status:** experimental. AI suggestions can be wrong: review every plan and keep backups.
The application has no user login. The default configuration listens on loopback only; do not
expose it directly to the Internet or an untrusted network.

- Analyze PDFs and Word documents; review and correct suggested metadata before archiving.
- Copy by default; explicitly choose move if source removal is desired.
- Sort photos and videos into day folders, with preview and duplicate handling.
- Browse the media archive with filters, on-demand thumbnails, and a manual refresh button.
- Run locally on Linux or in Docker; no cloud account is required.

![AnalyseDocs overview after analyzing three example documents](docs/screenshot.png)

Document content is sent to Ollama at `127.0.0.1:11434`, so keep that service on a trusted host.
Downloading models and build dependencies requires Internet access. Plans, logs, settings, and cached
previews can contain sensitive information. See [Security](SECURITY.md) and the
[German guide](README.de.md) for network access and SMB limitations.

## Organize photos and videos

Select one or more media folders and preview the proposed dates and destination paths.
AnalyseDocs uses available capture metadata and falls back to other dates when necessary;
review any warnings before copying or moving files into chronological day folders
(`YYYY-MM-DD`). Copies are the default, so the originals remain in place.

Open the sorted archive in the media gallery to browse photos and videos by date, filter
by media type or period, and choose newest or oldest first. The example below uses
synthetic images and video.

![Media gallery showing example images and a video in chronological order](docs/gallery-screenshot.png)

## Quick start with Docker on Linux

Install Docker Engine, Docker Compose, and Ollama. Start Ollama on the host and install a
vision-capable model, by default `gemma4:e4b`:

```bash
ollama pull gemma4:e4b
./scripts/install.sh
```

The script creates `.env` and default directories only on first run, builds the image, and starts
the application. Open <http://127.0.0.1:5185>. Edit `.env` for different directories or port;
existing configuration is not overwritten. Docker uses host networking and is intended for Linux.
To stop it, run `docker compose down`.

For manual setup, SMB, SELinux, optional LAN access, model configuration, and troubleshooting,
see the [German guide](README.de.md).

## Run without Docker

Install .NET SDK 10, Node.js 22.13+ or 24+, npm, Poppler, and FFmpeg. LibreOffice is needed for
Word conversion; Tesseract with German language data is recommended for OCR. Ollama is required
for document analysis, but not for browsing and sorting media.

```bash
npm ci --prefix Web
npm --prefix Web run build
dotnet run --project Web/AnalyseDocs.Web.csproj --no-launch-profile
```

Open <http://127.0.0.1:5185> and select your folders in the UI. Optional local defaults can be
set in `Web/appsettings.Local.json`, which must not be committed; see the
[configuration instructions](README.de.md#start-ohne-docker).

## Validation

```bash
dotnet build Web/AnalyseDocs.Web.csproj -c Release
dotnet run --project tests/AnalyseDocs.Tests.csproj -c Release
dotnet run --project tests/WebTests/AnalyseDocs.Web.Tests.csproj -c Release
```

The test projects are executable test runners, not `dotnet test` projects.
For the optional FFmpeg tests and the CLI, see the [German guide](README.de.md#tests).

## Project information

- [Project website](https://analysedocs.dev/) (available after GitHub Pages and the domain are configured)
- [Contribution guide](CONTRIBUTING.md) · [Security policy](SECURITY.md) · [License](LICENSE)
- [AI development disclosure](AI_DISCLOSURE.md) · [Support](SUPPORT.md) · [Changelog](CHANGELOG.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md) · [Social media materials](docs/SOCIAL-MEDIA.md)
- Related project: [HomeDMS](https://github.com/cbries/localdms), a separate document management system.
