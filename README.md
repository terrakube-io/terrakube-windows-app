# Terrakube Watch for Windows

A Windows 11 x64 tray application for following Terrakube projects, reviewing infrastructure drift and opening the right job in your browser. Native C# and WPF, packaged as a self-contained .NET 10 executable.

| Projects | Attention | Activity |
|:---:|:---:|:---:|
| ![Watched projects and workspace status bars](docs/screenshots/projects.png) | ![Policy, failure, approval and drift alerts](docs/screenshots/attention.png) | ![Recent runs with plan changes](docs/screenshots/activity.png) |

These screenshots were rendered by the packaged Windows application in offline demo mode. They show synthetic data.

## Try the preview

1. In [Windows build](https://github.com/terrakube-io/terrakube-windows-app/actions/workflows/build.yml), open a successful run on `main` and download **TerrakubeWatch-win-x64** under **Artifacts**. Sign in to GitHub with access to this repository. Extract the ZIP into a permanent folder. [Tagged releases](https://github.com/terrakube-io/terrakube-windows-app/releases) also include the EXE and SHA256SUMS when available.
2. In PowerShell in that folder, compare the checksum, then launch the sample dashboard.

```powershell
$expected = ((Get-Content .\SHA256SUMS -Raw) -split '\s+')[0]
if ((Get-FileHash .\TerrakubeWatch.exe -Algorithm SHA256).Hash -ne $expected) {
    throw "Checksum mismatch"
}
.\TerrakubeWatch.exe --demo
```

3. Select **Attention → Drift alerts**. Compare the paused check with the completed run that still found drift. Open **Projects → finops-workloads** for a sample monthly estimate. Demo data is synthetic. The demo never contacts a server, reads saved credentials or persists settings.
4. Right-click the cube and choose **Exit**. Start `TerrakubeWatch.exe` normally to sign in.

No separate .NET runtime, Terraform CLI, administrator installation or Windows restart is required. This preview is not Authenticode signed. Check the source and checksum, and follow your organization's software policies. First launch may take a few seconds while the runtime extracts native files.

## Connect to Terrakube

Use HTTPS URLs reachable from **the Windows laptop**. The desktop needs to trust the server certificate. For a private CA, use your organization's normal trust installation process. The API must expose Terrakube's Terraform CLI browser login broker.

| Deployment | API base | Web UI base |
|---|---|---|
| Shared domain | `https://tk.example.com/api` | Leave blank for `https://tk.example.com` |
| Separate domains | `https://api.example.com` | `https://tk.example.com` |
| Devcontainer on this same PC | `https://terrakube-api.localhost` | `https://terrakube.localhost` |

If your devcontainer is on another machine, `.localhost` on the laptop points at the laptop. Use the deployment's reachable HTTPS names, matching certificates and broker discovery URLs. The identity provider and UI must also be reachable. The final browser callback goes to the laptop's own loopback address.

1. Select **Sign in with browser**. Confirm the server, sign in, choose a short token lifetime and approve the Terraform / OpenTofu CLI client. Return to the tray.
2. Filter organizations, search project names and check the projects to watch. **Unassigned workspaces** includes workspaces outside a project. Click **Done**. Select the gear to revisit these settings.
3. Choose an interval or **Manual only**. The optional faster mode polls at most every 15 seconds while jobs are active. Manual mode still loads on launch and watchlist changes. Notifications for new failures and approvals are optional.
4. Enable **Start at Windows sign-in** to register the current EXE location for your user account. Move the EXE to its permanent location first.

## Use the tray

- Click the purple cube by the clock to toggle the panel. Check the hidden-icons menu if it isn't visible. The badge counts failed runs and pending approvals. A plus sign means more than nine.
- Double-click for the Terrakube web UI. Right-click for refresh, settings, sign-out and exit. Pin the panel to keep it visible while working. The close button hides it. Escape goes back.
- **Projects** shows the distribution of workspace states. Open a project for its workspaces and pending plan totals.
- **Attention** highlights failures, approval requests, non-compliant workspaces, drift and paused checks. Filters can overlap. A successful check can still detect drift.
- **Activity** lists the newest available job for each workspace, ordered by creation time. Narrow it to an organization or project. Open a run for plan changes, compliance, policy and optional Infracost details.
- **Open run in Terrakube** launches the exact run in the browser. Approvals and changes happen in Terrakube. This client only monitors infrastructure.

### Explore the demo

| Drift workspaces | Drift alerts | Infracost and policy |
|:---:|:---:|:---:|
| ![Workspace list for the drift project](docs/screenshots/workspaces.png) | ![Paused checks and a successful job with drift](docs/screenshots/drift.png) | ![Sample monthly estimate and run policy](docs/screenshots/cost.png) |

| Dark dashboard | Watchlist settings |
|:---:|:---:|
| ![Dark project overview](docs/screenshots/dark.png) | ![Organization, project search and notification settings](docs/screenshots/settings.png) |

## Session and troubleshooting

The browser flow uses the advertised `terraform-cli` client, OAuth authorization code with PKCE S256 and a temporary loopback listener on 127.0.0.1 within ports 10000–10010. The broker must advertise the configured API's `/oauth/authorize` and `/oauth/token` URLs under `login.v1` in `/.well-known/terraform.json`. Check `TerraformLoginEnabled` and the public API URL if discovery fails.

The token may carry your full account permissions. Use a least-privileged account. Windows Credential Manager holds it as a generic credential scoped to the current Windows logon session. Exiting the app keeps the session available for restart. Sign out to clear it locally and revoke it separately in Terrakube if needed. Preferences under `%LOCALAPPDATA%\TerrakubeWatch\settings.json` contain URLs, project names and IDs, and monitoring options. They contain no bearer token.

- **401 or expired token** — sign in again. **403** — check permissions and refresh. Other readable projects remain available when a project is denied.
- **Database reset** — remove unavailable selections and select the new project IDs. Identical names can have different IDs.
- **No job link** — the GraphQL query uses a 90-day window. Older workspaces may show only a last-known status. Missing plan counts are distinct from zero changes.
- **No cost information** — job context may omit Infracost. An estimation error can coexist with a successful job.
- **No notification** — check Windows notifications and Do not disturb. Windows controls whether tray balloons appear.
- **Upgrade or remove** — disable launch at sign-in before moving or removing the EXE. Sign out before uninstalling. Choose **Exit** before replacing or deleting the executable. Delete the local settings folder if you also want to remove your watchlist.

## Build and test

Use the .NET 10 SDK on Windows. No external UI libraries are required.

```powershell
dotnet run --project tests -c Release
dotnet run --project src/Watch -- --demo
dotnet publish src/Watch -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o dist
```

Exit the demo before running the packaged smoke test. It checks a temporary synthetic credential in Windows Credential Manager, removes it, and renders the WPF screens into `screens/` using synthetic data.

```powershell
$p = Start-Process .\dist\TerrakubeWatch.exe -ArgumentList '--smoke-test' -Wait -PassThru
if ($p.ExitCode) { throw "Smoke test failed" }
```

The core tests also run on Linux with loopback access. Windows targeting is enabled for cross-publishing. GitHub Actions tests pull requests and branch pushes, packages the x64 binary and uploads the checksum and screenshots. A version tag such as `v0.1.0` runs the same checks and publishes the executable and checksum to GitHub Releases.
