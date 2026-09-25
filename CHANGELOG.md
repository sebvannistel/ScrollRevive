# Changelog

## 0.2.0 - 2026-09-25

- Renamed WheelSentry to ScrollRevive to avoid an established commercial-name
  collision and better describe the utility's purpose.
- Added a before/after animation and live-diagnostics preview.
- Added deterministic production-path tests for bounce filtering, intentional
  reversals, adaptive timing bounds, and the 100-event history limit.
- Added replay validation using an anonymized trace captured from a faulty USB
  mouse.
- Added release, build, Windows, and MIT badges plus clearer zero-configuration
  positioning and public-release documentation.
- Improved generated release notes and renamed all downloadable artifacts.

## 0.1.1 - 2026-09-25

- Added permanent direct-download links to the README.
- Renamed the portable release asset to `WheelSentry-portable.zip` so the
  latest-release URL remains stable across future versions.

## 0.1.0 - 2026-09-25

- Initial preview release under the WheelSentry name.
- Adaptive 60-300 ms direction-lock tuning from confirmed encoder bounces.
- Manual timing presets from 100-400 ms.
- Recognition of sustained intentional reversals.
- Live in-memory diagnostics capped at the latest 100 wheel events.
- Per-user installer with optional automatic startup and clean uninstallation.
- Portable release package and SHA-256 checksums.
