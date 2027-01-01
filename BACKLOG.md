# Backlog

## Reproducible build

**Status:** Two Store packages of one commit, built in different folders, have the same files
inside on x86, x64 and ARM64. `scripts/compare-packages.ps1` lists differing files.
`.github/workflows/release.yml` builds and attests the Store package for every pushed version
tag, `ffmpeg.exe` included.

**Still unchecked:**

- The release workflow has not run yet.
- A build on another machine, `ffmpeg.exe` included.
- Whether the Store changes any inner files.

## Fewer permissions

**Status:** `Package.appxmanifest` asks only for `runFullTrust`, which gives the app the same
access as any desktop program. Without it the app has to run in a sandbox (AppContainer).

These parts would each need another solution:

- Reading clips and root folders by path on any drive. A sandboxed app only reaches what is
  granted to it, for example folders picked in a dialog.
- `ffmpeg.exe`, which would run in the same sandbox and could not open clips by path either.
- Moving clips to the recycle bin through the shell.
- Showing a clip in its folder by starting `explorer.exe`.
