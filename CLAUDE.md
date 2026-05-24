# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
dotnet build
dotnet run --project OsrsCalcTool.Api   # http://localhost:5023, API docs at /scalar
dotnet publish -c Release
```

No test projects exist in this repository.

## Architecture

Single ASP.NET Core 10 Web API (no test project, no database). All skill data is hardcoded as static C# classes.

**Request flow:** Controller → Service → External HTTP upstream

**Controllers** (`OsrsCalcTool.Api/Controllers/`) — 4 thin controllers, all logic in services:
- `PlayerController` — player hiscores from `secure.runescape.com`
- `PricesController` — Grand Exchange prices from `prices.runescape.wiki`
- `SkillsController` — static skill metadata (actions, XP, quests, outfits, farming patches)
- `ImagesController` — item sprites and skill icons, served as base64 data URIs

**Services** (`OsrsCalcTool.Api/Services/`) — registered in `Program.cs`:
- `OsrsGrandExchangeService` — **Singleton** with a 5-minute in-memory cache shared across all requests; prevents thundering herd on the wiki price API
- `OsrsHiscoreService` — Transient; parses plaintext CSV from the OSRS hiscore endpoint
- `ItemImageService` — Transient; hybrid disk + memory cache at the path from `CachePath` config key
- `SkillIconService` — Transient; same hybrid caching pattern as `ItemImageService`

**Models** (`OsrsCalcTool.Api/Models/`) — 27 static `<Skill>Data` classes contain hardcoded action lists, XP values, and requirements. `ExperienceTable` provides level↔XP lookups. No ORM or database.

## Key Design Decisions

**No `UseHttpsRedirection()`** — TLS is terminated by Cloud Run before reaching the container. Adding HTTPS redirection would break the nginx BFF proxy with 301 redirect loops.

**CORS policy "Angular"** — allows `http://localhost:4200` and `https://localhost:4200` only. Defined in `Program.cs`.

**Cache path** — configured via `CachePath` in `appsettings.json`. Production: `/tmp/osrs-cache`. Development: empty string (relative `./cache/`).

## Deployment

**CI/CD:** GitHub Actions → Docker → GCP Artifact Registry → Cloud Run (OpenTofu IaC in `infra/`)

- `docker-build-push.yml` runs on every push to `main`; tags image with commit SHA and `latest`
- `deploy.yml` requires manual approval via GitHub environment "production"; uses OpenTofu to apply `infra/`
- Cloud Run scales 0–10 instances; ingress is `INGRESS_TRAFFIC_ALL` with IAM auth (osrs-ui service account granted invoker role from the UI infra repo)

## Git Workflow

Before making any changes, always start from a fresh branch off latest main:

```bash
git checkout main
git pull
git fetch --prune
git checkout -b feature/your-feature-name
```

- Work on feature branches (`feature/my-fix`), then open a PR to `main`
- Never push directly to `main` or merge PRs — the repo owner handles review and merge
- To clean up stale local branches after remote branches are deleted: `git fetch --prune` removes stale remote-tracking refs; then `git branch -d <branch>` to delete the local copy

## Commit Convention

Use Conventional Commits: `feat:`, `fix:`, `chore:`, `docs:`, `refactor:`. Add `Co-authored-by:` trailer.
