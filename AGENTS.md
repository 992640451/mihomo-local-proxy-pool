# Repository workflow

Choose the workflow by the affected runtime. For changes affecting both Windows and Docker, follow both workflows. Documentation-only and workflow-only edits require neither build.

## Windows desktop

- For Windows-only changes (normally `desktop/windows/**`), do not start Docker Desktop or containers, run Docker commands, or start `docker:watch`. Accompanying documentation or workflow edits do not change this rule.
- Build from the repository root with `powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -M7` and run checks covering the changed behavior. See `desktop/windows/m7/README.md` for packaging and regression tests.
- Keep the local Windows installation in sync. If it already contains the verified change, skip reinstallation. Otherwise use the installer or signed update package, preserve user data and rollback support, and verify the installed change. Coordinate any interruption of active proxy sessions with the user.
- After validation, commit the task's source and workflow changes, push to the current branch's upstream, and verify local and remote commit IDs match. Exclude unrelated edits, local deployment settings, secrets and build artifacts. Report any incomplete step.

## Web and Docker

- After changing the web application (`src/`), server (`server/`), shared runtime (`shared/`), or dependencies or container files affecting the Docker deployment, run `npm run docker:update` before handing the work back. This rebuilds and recreates the local application container and waits for its health check.
- During iterative development of these components, prefer `npm run docker:watch`; keep it running so Compose rebuilds the application container whenever relevant project files change.
- Do not use `docker compose down -v` unless the user explicitly asks to delete persistent subscriptions, sessions, and port-pool data.
