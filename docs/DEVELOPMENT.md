# Development and test guide

PowerTrace is a Windows 11 x64 WPF application. First build is a **read-only preview**; see [the product specification](PRODUCT_DESIGN.md) for planned stable features.

## Build and run on Windows

Install .NET 8 SDK. From the repository root:

```powershell
dotnet run --project tests/PowerTrace.Replay -c Release
dotnet run --project src/PowerTrace -c Release
dotnet publish src/PowerTrace/PowerTrace.csproj -c Release -r win-x64 --self-contained true -o out/PowerTrace
```

The portable output is a directory, not a single executable: keep all files together. Open `PowerTrace.exe`; there is no installation step, driver, external telemetry account, or elevation requirement. The unsigned preview may show a provenance warning; signed release is not ready. For the machine-readable build check use `PowerTrace.exe --smoke` (one read, no visible UI, no local database). On a runner without battery hardware this only validates the no-hardware code path.

## What to verify on an actual laptop

1. Start plugged in and confirm AC is distinguished from the battery charge flag. Check whether the machine exports watt readings or properly reports missing data.
2. If safe, perform one ordinary unplug/replug and compare the timeline against Windows. Verify window close leaves the app in the tray and tray Exit removes it.
3. Run a normal ten-minute diagnostic and check any observed discharge against the source, percentage, and watts card. For meaningful A/B, use authorized compatible adapters under comparable conditions.
4. Test sleep and resume, a system without a battery, keyboard navigation, DPI scaling, paused persistence, repeat exports, and history deletion. Replay cases are synthetic; they do not certify the user's hardware.
5. Review the exported file before sharing it. This repository is public; never attach personal diagnostic logs.

## Preview boundaries

- Reads battery telemetry through documented Windows interfaces, uses SQLite for local records, and links to Windows settings. Monitoring is read-only. The optional timeout panel writes only an explicitly confirmed display/sleep timeout on the current plan, with verification and one in-session undo; physical Windows write/undo validation is required. It does not control charge ceilings or measure wall/adapter output.
- In-session A/B is in memory, not a permanent historical comparison browser. Persisted capacity snapshots use Windows enumeration slot, not a persistent battery identity; displayed snapshots are intentionally not treated as a single pack aging curve.
- Charging reminders accept 50–100% and are persisted. The notification is not a hardware stop; real limits must be configured in a supported OEM or BIOS interface. No OEM API, signed installer, adapter instruments, GPU telemetry, or security-setting changes. Device support, real power overhead, and accessibility still require physical Windows validation.
