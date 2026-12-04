# Release Candidate Notes

## Release model

AeroHub currently targets a local dev-first deployment model:

- backend: ASP.NET Core API in `src/backend/AeroHub.Api`
- frontend: Vite React app in `src/frontend/AeroHub.Web`
- runtime contract: API + SignalR hub on localhost, frontend served separately in development and by the backend (from `wwwroot`) in packaged builds

This keeps the project easy to validate while still exposing a production-style runtime contract for release candidate testing.

## Versioning

The release version lives in three places, changed together:

- `src/backend/Directory.Build.props` (`<Version>`): every backend assembly, and the version `/api/health` and operator diagnostics report
- `installer/AeroHub.iss` (`MyAppVersion`): the installed app's version in Windows
- `src/frontend/AeroHub.Web/package.json` (`version`, via `npm version <x.y.z> --no-git-tag-version`)

A release is tagged `v<x.y.z>` on `main`, with the Windows installer attached.

## Packaging flow

From the repository root:

```powershell
.\scripts\package-release.ps1
```

The script stops at the first failing step, because it checks every native command's exit code. It installs the frontend with `npm ci` and produces `release/aerohub-rc`:

- `backend/`: `dotnet publish` output (framework-dependent, so it needs the .NET 8 runtime), with the React build in `backend/wwwroot` so the API serves the UI.
- `fixtures/`: the aircraft registry database and sample imports. The backend finds them by walking up from its own folder.
- `docs/` and `README.md`.

Run it with `dotnet release\aerohub-rc\backend\AeroHub.Api.dll --urls http://localhost:5157`. The working directory doesn't matter: when it holds no `appsettings.json`, the API uses its own folder as the content root.

For a self-contained Windows installer, use `.\scripts\package-installer.ps1` (see the README).

## Release-candidate checks

The release candidate should include:

- backend build succeeded in Release mode
- frontend asset build succeeded
- docs and fixtures shipped with the bundle
- API health and operator diagnostics endpoints respond on the deployed build
- SignalR remains connected after a browser reload
- storage snapshot export and retention remain operational

## Operator diagnostics

The backend exposes `/api/diagnostics/operator` and reports:

- backend service name + version + environment
- active decoders and active imports
- stream queue depth
- warning count and recent warning codes
- storage usage in bytes
- overall system health summary

This is intended for an operator dashboard and for release-candidate smoke checks.
